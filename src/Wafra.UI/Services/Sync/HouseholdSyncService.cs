using System.Security.Cryptography;
using System.Text.Json;
using Wafra.Core;

namespace Wafra.UI.Services.Sync;

public enum SyncPhase { Off, Idle, Syncing, Error }

/// <summary>
/// Live household sync, end-to-end encrypted. Every phone in a household publishes its whole ledger as one encrypted snapshot
/// (<see cref="SyncCrypto"/>, key from the invite link) and merges the partners' snapshots with the same per-record
/// last-write-wins merge as the partner file (WafraService.MergeHousehold). The server stores only ciphertext.
/// <para>A round: list the household's device heads → for each partner head with a generation not merged yet: download,
/// decrypt, merge → if the local ledger fingerprint differs from the last one published, publish a new generation.
/// Merging is idempotent and commutative, so the phones converge and then stop writing.</para>
/// Runs on start, on resume, a few seconds after each local save, every <see cref="HouseholdSyncOptions.PollInterval"/>
/// while the app runs, and on "Sync now".
/// </summary>
public sealed class HouseholdSyncService : IDisposable
{
    private const string KeyKey = "sync.key", SeenKey = "sync.seen", PushedKey = "sync.pushed";

    private readonly AppState _app;
    private readonly IHouseholdCloud _cloud;
    private readonly ISyncLocalStore _store;
    private readonly HouseholdSyncOptions _opt;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, long> _failed = new(StringComparer.Ordinal); // this session only: retried after a restart
    private HouseholdKey? _key;
    private Dictionary<string, long> _seen = new(StringComparer.Ordinal);
    private string? _pushedFingerprint;
    private CancellationTokenSource? _debounce;
    private bool _started, _applying;

    public HouseholdSyncService(AppState app, IHouseholdCloud cloud, ISyncLocalStore store, HouseholdSyncOptions options)
    {
        _app = app; _cloud = cloud; _store = store; _opt = options;
    }

    public bool IsAvailable => _opt.IsConfigured && SyncCrypto.IsSupported;
    public bool IsJoined => _key is not null;
    public SyncPhase Phase { get; private set; } = SyncPhase.Off;
    /// <summary>Last problem (offline, auth, denied, key, err_merge_version, err_currency…); null when the last round was clean.</summary>
    public string? ErrorCode { get; private set; }
    public DateTimeOffset? LastSynced { get; private set; }
    /// <summary>Other phones currently publishing in this household.</summary>
    public int PartnerDevices { get; private set; }
    public string? InviteLink => _key?.InviteLink(_opt.InviteBaseUrl);
    public event Action? Changed;

    /// <summary>Loads the household key (if any) and starts the background rounds. Idempotent. Call it on the UI renderer
    /// context (MainLayout): every round continues there, so the ledger is never read while the UI changes it.</summary>
    public async Task StartAsync()
    {
        if (_started || !IsAvailable) return;
        _started = true;
        var code = await _store.GetAsync(KeyKey);
        if (code is not null && HouseholdKey.TryParse(code, out var k))
        {
            _key = k;
            _seen = Deserialize(await _store.GetAsync(SeenKey));
            _pushedFingerprint = await _store.GetAsync(PushedKey);
            Phase = SyncPhase.Idle;
        }
        _app.Saved += OnSaved;
        _app.Resumed += OnResumed;
        _ = LoopAsync(_stop.Token);
    }

    /// <summary>Starts a new household for this phone; returns the invite link to send.</summary>
    public async Task<string> CreateAsync()
    {
        await StartAsync();
        await JoinCoreAsync(HouseholdKey.Create());
        return InviteLink!;
    }

    /// <summary>Joins the household of an invite: this phone's ledger and the partner's are merged both ways.</summary>
    public Task JoinAsync(HouseholdKey key) => JoinCoreAsync(key);

    private async Task JoinCoreAsync(HouseholdKey key)
    {
        await StartAsync();
        await _lock.WaitAsync();
        try
        {
            _key = key;
            _seen = new(StringComparer.Ordinal);
            _pushedFingerprint = null;
            _failed.Clear();
            await _store.SetAsync(KeyKey, key.Code);
            await _store.SetAsync(SeenKey, null);
            await _store.SetAsync(PushedKey, null);
            Phase = SyncPhase.Idle;
        }
        finally { _lock.Release(); }
        await SyncNowAsync();
    }

    /// <summary>Leaves the household: removes this phone's snapshot from the server and forgets the key. Local data stays.</summary>
    public async Task LeaveAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (_key is { } k)
            {
                try
                {
                    var tag = k.DeviceTag(_app.State.Settings.DeviceId);
                    var mine = (await _cloud.ListAsync(k.HouseholdId)).FirstOrDefault(h => h.DeviceTag == tag);
                    if (mine is not null) await _cloud.DeleteAsync(k.HouseholdId, mine);
                }
                catch (Exception e) when (e is HouseholdSyncException or TaskCanceledException) { /* offline: the key is gone anyway */ }
            }
            _key = null;
            _seen = new(StringComparer.Ordinal);
            _pushedFingerprint = null;
            await _store.SetAsync(KeyKey, null);
            await _store.SetAsync(SeenKey, null);
            await _store.SetAsync(PushedKey, null);
            Phase = SyncPhase.Off; ErrorCode = null; LastSynced = null; PartnerDevices = 0;
        }
        finally { _lock.Release(); }
        Changed?.Invoke();
    }

    /// <summary>One sync round now (waits for a running one, then runs).</summary>
    public async Task SyncNowAsync()
    {
        if (_key is null || !_app.Ready) return;
        await _lock.WaitAsync();
        try { await RoundAsync(_stop.Token); }
        finally { _lock.Release(); }
    }

    private async Task RoundAsync(CancellationToken ct)
    {
        var key = _key;
        if (key is null) return;
        Phase = SyncPhase.Syncing;
        Changed?.Invoke();
        string? problem = null;
        try
        {
            var hid = key.HouseholdId;
            var myTag = key.DeviceTag(_app.State.Settings.DeviceId);
            var heads = await _cloud.ListAsync(hid, ct);
            var seenChanged = false;
            foreach (var h in heads.Where(h => h.DeviceTag != myTag))
            {
                if (_seen.TryGetValue(h.DeviceTag, out var g) && g >= h.Generation) continue;
                if (_failed.TryGetValue(h.DeviceTag, out var fg) && fg >= h.Generation) { problem ??= "retry"; continue; }
                var blob = await _cloud.ReadAsync(hid, h, ct);
                if (blob is null) continue; // replaced meanwhile: next round
                string json;
                try { json = SyncCrypto.Open(key.EncryptionKey, blob, SyncCrypto.AssociatedData(hid, h.DeviceTag, h.Generation)); }
                catch (Exception e) when (e is CryptographicException or InvalidDataException) { _failed[h.DeviceTag] = h.Generation; problem = "key"; continue; }
                try
                {
                    _applying = true;
                    await _app.MergeRemoteAsync(json);
                }
                catch (SyncRetryException) { continue; }
                catch (DomainException e) { _failed[h.DeviceTag] = h.Generation; problem = e.Code; continue; }
                finally { _applying = false; }
                _seen[h.DeviceTag] = h.Generation;
                seenChanged = true;
            }
            if (seenChanged) await _store.SetAsync(SeenKey, JsonSerializer.Serialize(_seen));

            var mine = heads.FirstOrDefault(h => h.DeviceTag == myTag);
            var fp = AppState.LedgerFingerprint(_app.State);
            if (mine is null || fp != _pushedFingerprint)
            {
                var gen = Math.Max(mine?.Generation ?? 0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) + 1;
                var json = _app.Core.ExportJson(_app.State, includeDeleted: true);
                var blob = SyncCrypto.Seal(key.EncryptionKey, json, SyncCrypto.AssociatedData(hid, myTag, gen));
                await _cloud.WriteAsync(hid, myTag, gen, blob, mine, ct);
                _pushedFingerprint = fp;
                await _store.SetAsync(PushedKey, fp);
            }
            PartnerDevices = heads.Count(h => h.DeviceTag != myTag);
            LastSynced = DateTimeOffset.Now;
            ErrorCode = problem == "retry" ? ErrorCode : problem;
            Phase = ErrorCode is null ? SyncPhase.Idle : SyncPhase.Error;
        }
        catch (HouseholdSyncException e) { ErrorCode = e.Code; Phase = SyncPhase.Error; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { ErrorCode = "offline"; Phase = SyncPhase.Error; }
        catch (JsonException) { ErrorCode = "http_500"; Phase = SyncPhase.Error; }
        Changed?.Invoke();
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            await TryRoundAsync(ct);
            using var timer = new PeriodicTimer(_opt.PollInterval);
            while (await timer.WaitForNextTickAsync(ct)) await TryRoundAsync(ct);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>A background round: skipped when one is already running.</summary>
    private async Task TryRoundAsync(CancellationToken ct)
    {
        if (_key is null || !_app.Ready || !await _lock.WaitAsync(0, ct)) return;
        try { await RoundAsync(ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { Phase = SyncPhase.Error; ErrorCode ??= "http_500"; }
        finally { _lock.Release(); }
    }

    private void OnSaved()
    {
        if (_applying || _key is null) return;
        _debounce?.Cancel();
        _ = DebouncedRoundAsync((_debounce = new CancellationTokenSource()).Token);
    }

    // Awaits resume on the caller's context (the UI renderer): State is only ever read or replaced there.
    private async Task DebouncedRoundAsync(CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(3), token); }
        catch (OperationCanceledException) { return; }
        await TryRoundAsync(_stop.Token);
    }

    private void OnResumed() => _ = TryRoundAsync(_stop.Token);

    private static Dictionary<string, long> Deserialize(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new(StringComparer.Ordinal);
        try { return new(JsonSerializer.Deserialize<Dictionary<string, long>>(json) ?? new(), StringComparer.Ordinal); }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _app.Saved -= OnSaved;
        _app.Resumed -= OnResumed;
    }
}
