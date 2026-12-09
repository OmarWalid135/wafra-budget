using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.JSInterop;
using Wafra.Core;

namespace Wafra.Web.Services;

/// <summary>
/// <see cref="IWafraStore"/> on the browser's localStorage (key <c>wafra.net.v1</c>), via JS interop
/// (wwwroot/js/wafra-web.js). Stores the same state JSON as the MAUI SQLite store and the backup file, wrapped
/// in a small envelope with a revision number and the ledger generation (W70):
/// <c>{"wafraStore":1,"rev":N,"gen":"…","savedAt":"…","state":{…}}</c>. Envelopes written before W70 have no "gen" and read
/// as <see cref="StoreGeneration.Legacy"/>; the CAS requires revision AND generation to match, so a stale tab holding a
/// snapshot of a deleted ledger is refused even when the new ledger's revision equals its own.
///
/// <para><b>W02/W31 multi-tab safety.</b> Every save is a compare-and-swap on <c>rev</c> inside a cross-tab lock
/// (Web Locks API, localStorage-lease fallback), against the revision the caller's snapshot was loaded at
/// (<see cref="StoreSnapshot.Revision"/>, passed explicitly to <see cref="SaveAsync"/>; the store keeps no mutable
/// "known revision"). Snapshot revision = envelope rev + 1, so 0 means "key absent" and a legacy pre-envelope value
/// (JS rev 0) is revision 1. If another tab saved since the caller loaded, the save is refused
/// with <see cref="StoreConflictException"/> instead of silently erasing the other tab's entries. The refused state
/// is stashed under <c>wafra.net.v1.unsaved</c> (nothing typed is lost) and AppState keeps it in memory.
/// The <c>storage</c> event raises <see cref="ExternalChange"/> so AppState can reload.</para>
///
/// <para><b>W03 never mistake an error for a first run.</b> Only a truly absent key is a first run (null).
/// A read error, an empty/invalid value, or a ledger written by a newer app version throws
/// <see cref="InvalidDataException"/> (AppState shows Recovery) and blocks every write
/// (<see cref="StoreReadOnlyException"/>) until <see cref="ResetAsync"/> is called explicitly; ResetAsync copies
/// the unreadable raw value to <c>wafra.net.v1.corrupt.&lt;timestamp&gt;</c> and then removes the key, so the next
/// save is a first-run save (expected revision 0).</para>
/// </summary>
public sealed class LocalStorageWafraStore(WafraWebJs js) : IWafraStore, IWafraStoreEvents, IAsyncDisposable
{
    public const string StorageKey = "wafra.net.v1";
    public const string UnsavedKey = StorageKey + ".unsaved";
    /// <summary>W71: "Delete all data in progress" marker (see <see cref="WebDeviceDataPurge"/>); kept by leftover cleanup.</summary>
    public const string PurgeMarkerKey = "wafra.purge.pending";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DotNetObjectReference<LocalStorageWafraStore>? _selfRef;
    private string? _blockedReason;  // non-null = writes refused (W03)
    private bool _persistRequested;

    public event Action? ExternalChange;

    // JS-interop result types are deserialized by reflection: keep their members under trimming.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(ReadResult))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(CasResult))]
    public async Task<StoreSnapshot?> LoadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var module = await js.ModuleAsync();
            await WatchAsync(module);
            var read = await module.InvokeAsync<ReadResult>("storageRead", StorageKey);

            switch (read.Status)
            {
                case "missing":
                    _blockedReason = null;
                    return null; // the ONLY first-run case
                case "ok":
                    break;
                default:
                    throw Block($"Browser storage could not be read ({read.Error ?? "unknown error"}).");
            }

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
            return new StoreSnapshot(state, ToSnapshotRevision(read.Rev), StoreGeneration.Normalize(read.Gen));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<long> SaveAsync(WafraState s, long expectedRevision, string generation)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        if (!StoreGeneration.IsValid(generation)) throw new ArgumentException("Invalid ledger generation.", nameof(generation));
        var json = WafraJson.SerializeState(s); // before any I/O: a serialization bug can never half-write

        long newRevision;
        await _gate.WaitAsync();
        try
        {
            if (_blockedReason is not null)
                throw new StoreReadOnlyException("Saving is blocked until the stored data is recovered or reset: " + _blockedReason);

            var module = await js.ModuleAsync();
            long? jsExpected = expectedRevision == 0 ? null : expectedRevision - 1;
            var result = await module.InvokeAsync<CasResult>("storageCas", StorageKey, jsExpected, generation, json);
            switch (result.Status)
            {
                case "ok":
                    newRevision = ToSnapshotRevision(result.Rev);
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
        return newRevision;
    }

    /// <summary>Envelope rev (JS; 0 = legacy pre-envelope value) → snapshot revision (0 reserved for "absent").</summary>
    private static long ToSnapshotRevision(long? jsRev) => (jsRev ?? 0) + 1;

    /// <summary>
    /// Explicit user decision on the Recovery screen ("start fresh" / "restore a backup"): keeps a copy of the
    /// unreadable raw value, then removes the key: the next save is a first-run save (expected revision 0).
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
            if (read.Status == "ok")
            {
                var removeErr = await module.InvokeAsync<string>("storageRemove", StorageKey);
                if (!string.IsNullOrEmpty(removeErr))
                    throw new IOException($"Could not clear the old data ({removeErr}); a copy was kept, nothing else changed.");
            }
            _blockedReason = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// W64: true for every localStorage key Wafra writes: the ledger (<c>wafra.net.v1</c>), its unsaved stash and recovery
    /// copies (<c>wafra.net.v1.*</c>), the reminder schedule (<c>wafra.notif.v1</c>) and any other <c>wafra.</c> key,
    /// plus the cross-tab lease keys (<c>wafra-store:…</c>). Keys of other sites' apps on the same origin are kept.
    /// </summary>
    public static bool IsWafraKey(string? key) =>
        key is not null && (key.StartsWith("wafra.", StringComparison.Ordinal) || key.StartsWith("wafra-store:", StringComparison.Ordinal));

    /// <summary>
    /// W64 "Delete all data": removes every Wafra key (<see cref="IsWafraKey"/>), the ledger included, so the next save is
    /// a first-run save (revision 0). Throws if storage cannot be listed or a key cannot be removed.
    /// </summary>
    public async Task PurgeAllAsync()
    {
        await DeleteLedgerAsync();
        await DeleteLeftoversAsync(keepMarker: false);
    }

    /// <summary>W71 step 1 of Delete all data: removes the ledger key only (first destructive step; throws if it failed,
    /// in which case nothing was removed). The next save is a first-run save.</summary>
    public async Task DeleteLedgerAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var module = await js.ModuleAsync();
            var err = await module.InvokeAsync<string>("storageRemove", StorageKey);
            if (!string.IsNullOrEmpty(err)) throw new IOException($"Could not delete the ledger ({err}); nothing was deleted.");
            _blockedReason = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>W71 resume: removes the stored ledger unless it is the fresh one (<paramref name="keepGeneration"/>).
    /// An unreadable value is removed too. Returns true if a ledger was removed.</summary>
    public async Task<bool> DeleteLedgerUnlessGenerationAsync(string keepGeneration)
    {
        await _gate.WaitAsync();
        try
        {
            var module = await js.ModuleAsync();
            var read = await module.InvokeAsync<ReadResult>("storageRead", StorageKey);
            if (read.Status == "missing") return false;
            if (read.Status == "ok" && StoreGeneration.Normalize(read.Gen) == keepGeneration) return false;
            var err = await module.InvokeAsync<string>("storageRemove", StorageKey);
            if (!string.IsNullOrEmpty(err)) throw new IOException($"Could not delete the old ledger ({err}).");
            _blockedReason = null;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// W71 cleanup step (idempotent): removes every Wafra key EXCEPT the ledger (which may already be the fresh one) and,
    /// unless <paramref name="keepMarker"/> is false, the purge marker: unsaved stash, recovery copies, reminder schedule,
    /// lease keys. Tries every key, then throws if storage cannot be listed or any key could not be removed.
    /// </summary>
    public async Task DeleteLeftoversAsync(bool keepMarker = true)
    {
        await _gate.WaitAsync();
        try
        {
            var module = await js.ModuleAsync();
            var keys = await module.InvokeAsync<string[]?>("storageKeys")
                       ?? throw new IOException("Browser storage could not be listed; nothing was deleted.");
            var failed = new List<string>();
            foreach (var key in keys.Where(IsWafraKey))
            {
                if (key == StorageKey || (keepMarker && key == PurgeMarkerKey)) continue;
                var err = await module.InvokeAsync<string>("storageRemove", key);
                if (!string.IsNullOrEmpty(err)) failed.Add($"{key} ({err})");
            }
            if (failed.Count > 0) throw new IOException("Could not delete " + string.Join(", ", failed) + ".");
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
        /// <summary>W70: envelope "gen" (null = legacy envelope or pre-envelope value).</summary>
        public string? Gen { get; set; }
        public string? Error { get; set; }
    }

    public sealed class CasResult
    {
        public string Status { get; set; } = "";
        public long? Rev { get; set; }
        public string? Error { get; set; }
    }
}
