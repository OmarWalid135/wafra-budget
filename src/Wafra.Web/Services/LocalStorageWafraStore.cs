using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.JSInterop;
using Wafra.Core;

namespace Wafra.Web.Services;

/// <summary>
/// <see cref="IWafraStore"/> on the browser's localStorage (key <c>wafra.net.v1</c>), via JS interop
/// (wwwroot/js/wafra-web.js). Stores the same state JSON as the MAUI SQLite store and the backup file, wrapped
/// in a small envelope with a revision number: <c>{"wafraStore":1,"rev":N,"savedAt":"…","state":{…}}</c>.
///
/// <para><b>W02 multi-tab safety.</b> Every save is a compare-and-swap on <c>rev</c> inside a cross-tab lock
/// (Web Locks API, localStorage-lease fallback). If another tab saved since this tab loaded, the save is refused
/// with <see cref="StoreConflictException"/> instead of silently erasing the other tab's entries. The refused state
/// is stashed under <c>wafra.net.v1.unsaved</c> (nothing typed is lost) and AppState keeps it in memory.
/// The <c>storage</c> event raises <see cref="ExternalChange"/> so AppState can reload.</para>
///
/// <para><b>W03 never mistake an error for a first run.</b> Only a truly absent key is a first run (null).
/// A read error, an empty/invalid value, or a ledger written by a newer app version throws
/// <see cref="InvalidDataException"/> (AppState shows Recovery) and blocks every write
/// (<see cref="StoreReadOnlyException"/>) until <see cref="ResetAsync"/> is called explicitly; ResetAsync first copies
/// the unreadable raw value to <c>wafra.net.v1.corrupt.&lt;timestamp&gt;</c>.</para>
/// </summary>
public sealed class LocalStorageWafraStore(WafraWebJs js) : IWafraStore, IWafraStoreEvents, IAsyncDisposable
{
    public const string StorageKey = "wafra.net.v1";
    public const string UnsavedKey = StorageKey + ".unsaved";
    private const long ForceOverwrite = -1;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DotNetObjectReference<LocalStorageWafraStore>? _selfRef;
    private bool _loaded;
    private long? _rev;              // revision loaded/saved last; null = key was absent
    private string? _blockedReason;  // non-null = writes refused (W03)
    private bool _persistRequested;

    public event Action? ExternalChange;

    // JS-interop result types are deserialized by reflection: keep their members under trimming.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(ReadResult))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(CasResult))]
    public async Task<WafraState?> LoadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var module = await js.ModuleAsync();
            await WatchAsync(module);
            var read = await module.InvokeAsync<ReadResult>("storageRead", StorageKey);
            _loaded = true;

            switch (read.Status)
            {
                case "missing":
                    _rev = null;
                    _blockedReason = null;
                    return null; // the ONLY first-run case
                case "ok":
                    break;
                default:
                    throw Block($"Browser storage could not be read ({read.Error ?? "unknown error"}).");
            }

            _rev = read.Rev;
            var (stateJson, error) = Unwrap(read.Value);
            if (stateJson is null) throw Block(error!);

            var version = WafraJson.PeekVersion(stateJson);
            if (version is null) throw Block("Stored Wafra data has no readable version.");
            if (version > WafraService.StateVersion)
                throw Block($"Stored Wafra data was written by a newer app version (data v{version}, this app v{WafraService.StateVersion}). Update the app; nothing was changed.");

            WafraState? state;
            try { state = WafraJson.DeserializeState(stateJson); }
            catch (Exception ex) { throw Block("Stored Wafra data could not be read.", ex); }
            if (state is null) throw Block("Stored Wafra data is empty.");

            _blockedReason = null;
            return state;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(WafraState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var json = WafraJson.SerializeState(s); // before any I/O: a serialization bug can never half-write

        await _gate.WaitAsync();
        try
        {
            if (_blockedReason is not null)
                throw new StoreReadOnlyException("Saving is blocked until the stored data is recovered or reset: " + _blockedReason);
            if (!_loaded)
                throw new InvalidOperationException("LoadAsync must run before SaveAsync (the revision is unknown).");

            var module = await js.ModuleAsync();
            var result = await module.InvokeAsync<CasResult>("storageCas", StorageKey, _rev, json);
            switch (result.Status)
            {
                case "ok":
                    _rev = result.Rev;
                    break;
                case "conflict":
                    // Keep what this tab tried to save, so the entry is never lost even if the tab is closed.
                    await module.InvokeAsync<string>("storageSet", UnsavedKey, json);
                    throw new StoreConflictException("Updated in another tab: reload. Your unsaved change was kept.");
                default:
                    // e.g. QuotaExceededError, SecurityError (private mode). AppState keeps memory state and offers Retry.
                    throw new IOException($"Saving to browser storage failed: {result.Error ?? "unknown error"}");
            }
        }
        finally
        {
            _gate.Release();
        }

        if (!_persistRequested)
        {
            _persistRequested = true;
            // After the first successful save, ask the browser to make storage persistent (no eviction).
            _ = PersistAsync();
        }
    }

    /// <summary>
    /// Explicit user decision on the Recovery screen ("start fresh" / "restore a backup"): keeps a copy of the
    /// unreadable raw value, then allows the next save to overwrite whatever is stored.
    /// </summary>
    public async Task ResetAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var module = await js.ModuleAsync();
            var read = await module.InvokeAsync<ReadResult>("storageRead", StorageKey);
            if (read.Status == "ok" && !string.IsNullOrEmpty(read.Value))
            {
                var copyKey = $"{StorageKey}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}";
                var err = await module.InvokeAsync<string>("storageSet", copyKey, read.Value);
                if (!string.IsNullOrEmpty(err))
                    throw new IOException($"Could not keep a copy of the old data before reset ({err}); nothing was changed.");
            }
            _blockedReason = null;
            _loaded = true;
            _rev = ForceOverwrite;
        }
        finally
        {
            _gate.Release();
        }
    }

    [JSInvokable]
    public void OnExternalChange() => ExternalChange?.Invoke();

    private async Task WatchAsync(IJSObjectReference module)
    {
        if (_selfRef is not null) return;
        _selfRef = DotNetObjectReference.Create(this);
        await module.InvokeVoidAsync("watchStorage", StorageKey, _selfRef);
    }

    private async Task PersistAsync()
    {
        try { await (await js.ModuleAsync()).InvokeAsync<bool>("persistStorage"); }
        catch (JSException) { }
    }

    private InvalidDataException Block(string reason, Exception? inner = null)
    {
        _blockedReason = reason;
        return new InvalidDataException(reason, inner);
    }

    /// <summary>Returns the state JSON from the envelope, or the raw value for a legacy (pre-envelope) entry.</summary>
    private static (string? StateJson, string? Error) Unwrap(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, "Stored Wafra data is empty.");
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, "Stored Wafra data is not a JSON object.");
            if (root.TryGetProperty("wafraStore", out _))
            {
                return root.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.Object
                    ? (st.GetRawText(), null)
                    : (null, "Stored Wafra data has no state.");
            }
            return (raw, null); // legacy: the state itself (rev 0)
        }
        catch (JsonException)
        {
            return (null, "Stored Wafra data is not valid JSON.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_selfRef is not null)
        {
            try { await (await js.ModuleAsync()).InvokeVoidAsync("unwatchStorage"); } catch (JSException) { }
            _selfRef.Dispose();
            _selfRef = null;
        }
    }

    public sealed class ReadResult
    {
        public string Status { get; set; } = "";
        public string? Value { get; set; }
        public long? Rev { get; set; }
        public string? Error { get; set; }
    }

    public sealed class CasResult
    {
        public string Status { get; set; } = "";
        public long? Rev { get; set; }
        public string? Error { get; set; }
    }
}
