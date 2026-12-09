namespace Wafra.UI.Services;

/// <summary>
/// W64: "Delete all data" must erase EVERY copy Wafra controls on this device, not just overwrite the ledger. Called by
/// <see cref="AppState.ResetAllAsync"/> only after the typed confirmation, BEFORE the fresh ledger is written. A host
/// implementation removes the stored ledger itself (so the next save is a first-run save, revision 0) and every recovery
/// copy, unsaved stash, temporary share file and scheduled notification, and starts the FCM token cleanup when enabled.
/// Files the user exported or shared, and OS / cloud backups, are outside Wafra's control and are not touched.
/// <para>W71: a purge is a sequence of steps that can fail half-way. Hosts derive from <see cref="StagedDeviceDataPurge"/>:
/// a persisted "deletion in progress" marker is written before the first destructive step and removed only when every
/// step succeeded; an unfinished purge is resumed by <see cref="ResumePendingAsync"/> on the next start.</para>
/// </summary>
public interface IDeviceDataPurge
{
    /// <summary>
    /// Deletes the stored ledger and every other copy. <paramref name="newGeneration"/> is the generation of the fresh ledger
    /// that replaces it (a resumed purge never deletes that one).
    /// <list type="bullet">
    /// <item>Returns <see cref="DataPurgeOutcome.Completed"/>: everything was deleted.</item>
    /// <item>Returns <see cref="DataPurgeOutcome.CleanupPending"/>: the ledger is gone, some other copy is not yet; it is
    /// finished on the next start. The caller must treat the old data as deleted.</item>
    /// <item>Throws <see cref="DataPurgeNotStartedException"/>: nothing was deleted (the old data is still there).</item>
    /// </list>
    /// </summary>
    Task<DataPurgeOutcome> PurgeAsync(string newGeneration);

    /// <summary>W71: finishes an interrupted purge (called on start, before the ledger is loaded). Never throws.
    /// Returns true when a purge is still pending afterwards.</summary>
    Task<bool> ResumePendingAsync();
}

public enum DataPurgeOutcome
{
    /// <summary>Every Wafra copy on the device was deleted.</summary>
    Completed,
    /// <summary>The ledger was deleted, but some cleanup (share files, notifications, caches...) did not finish; it is retried
    /// on the next start.</summary>
    CleanupPending,
}

/// <summary>W71: Delete all data failed before anything was deleted: the old data is still there, nothing changed.</summary>
public sealed class DataPurgeNotStartedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Hosts without a purge (tests, default): Delete all data only overwrites the ledger.</summary>
public sealed class NoOpDeviceDataPurge : IDeviceDataPurge
{
    public bool IsNoOp => true;
    public Task<DataPurgeOutcome> PurgeAsync(string newGeneration) => Task.FromResult(DataPurgeOutcome.Completed);
    public Task<bool> ResumePendingAsync() => Task.FromResult(false);
}

/// <summary>The persisted "deletion in progress" marker: generation of the fresh ledger + whether the old ledger is gone.</summary>
public sealed record DataPurgeMarker(string Generation, bool LedgerDeleted)
{
    public string Serialize() => $"wafra-purge;v1;{Generation};{(LedgerDeleted ? 1 : 0)}";

    /// <summary>null for an unreadable value. An unreadable marker still means "a purge was started": the caller keeps
    /// treating it as pending with an unknown generation.</summary>
    public static DataPurgeMarker? Parse(string? text)
    {
        var p = (text ?? "").Trim().Split(';');
        if (p.Length != 4 || p[0] != "wafra-purge" || p[1] != "v1" || !Wafra.Core.StoreGeneration.IsValid(p[2]) || p[3] is not ("0" or "1"))
            return null;
        return new DataPurgeMarker(p[2], p[3] == "1");
    }
}

/// <summary>
/// W71: the crash- and failure-safe order of Delete all data, shared by every host.
/// <list type="number">
/// <item>Write the marker (fresh generation, ledger not yet deleted). Fails → nothing changed.</item>
/// <item>Delete the ledger (the first destructive step; a host does it as one operation). Fails → the marker is removed
/// again and nothing changed. (If even that fails, the purge is reported as pending: the next start deletes the old
/// ledger, as the user asked.)</item>
/// <item>Record "ledger deleted" in the marker, then run the idempotent cleanup of every other copy. Fails → the marker
/// stays: <see cref="DataPurgeOutcome.CleanupPending"/>.</item>
/// <item>Remove the marker.</item>
/// </list>
/// On the next start <see cref="ResumePendingAsync"/> finishes: deletes a stored ledger only if it is not the fresh one
/// (and only while the marker says the old ledger was not yet deleted), repeats the cleanup and removes the marker.
/// </summary>
public abstract class StagedDeviceDataPurge : IDeviceDataPurge
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The raw marker, or null when none is stored.</summary>
    protected abstract Task<string?> ReadMarkerAsync();
    /// <summary>Writes the marker durably (replace).</summary>
    protected abstract Task WriteMarkerAsync(string text);
    protected abstract Task ClearMarkerAsync();
    /// <summary>Deletes the stored ledger. If this throws, nothing was deleted.</summary>
    protected abstract Task DeleteLedgerAsync();
    /// <summary>Resume: deletes the stored ledger unless its generation is <paramref name="keepGeneration"/>.</summary>
    protected abstract Task DeleteLedgerUnlessAsync(string keepGeneration);
    /// <summary>Every other copy (journals, recovery copies, stash, share files, caches, notifications, FCM). Idempotent;
    /// tries every step, then throws if any failed. Must never delete the (possibly fresh) ledger itself.</summary>
    protected abstract Task CleanupAsync();
    /// <summary>Diagnostics only (exception TYPES, never data).</summary>
    protected virtual void LogFailure(string step, Exception ex) { }

    public async Task<DataPurgeOutcome> PurgeAsync(string newGeneration)
    {
        if (!Wafra.Core.StoreGeneration.IsValid(newGeneration)) throw new ArgumentException("Invalid generation.", nameof(newGeneration));
        await _gate.WaitAsync();
        try
        {
            try { await WriteMarkerAsync(new DataPurgeMarker(newGeneration, false).Serialize()); }
            catch (Exception ex) { LogFailure("marker", ex); throw new DataPurgeNotStartedException("Could not start deleting; nothing was changed.", ex); }

            try { await DeleteLedgerAsync(); }
            catch (Exception ex)
            {
                LogFailure("ledger", ex);
                try { await ClearMarkerAsync(); }
                catch (Exception ex2)
                {
                    // The marker stays: the next start deletes the old ledger. Report it as deleted-with-cleanup-pending,
                    // so the UI does not keep showing (or saving) data that is about to be removed.
                    LogFailure("marker-clear", ex2);
                    return DataPurgeOutcome.CleanupPending;
                }
                throw new DataPurgeNotStartedException("The ledger could not be deleted; nothing was changed.", ex);
            }

            var pending = false;
            try { await WriteMarkerAsync(new DataPurgeMarker(newGeneration, true).Serialize()); }
            catch (Exception ex) { LogFailure("marker-progress", ex); } // the generation guard still protects the fresh ledger
            try { await CleanupAsync(); }
            catch (Exception ex) { LogFailure("cleanup", ex); pending = true; }
            if (!pending)
            {
                try { await ClearMarkerAsync(); }
                catch (Exception ex) { LogFailure("marker-clear", ex); pending = true; }
            }
            return pending ? DataPurgeOutcome.CleanupPending : DataPurgeOutcome.Completed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> ResumePendingAsync()
    {
        await _gate.WaitAsync();
        try
        {
            string? raw;
            try { raw = await ReadMarkerAsync(); }
            catch (Exception ex) { LogFailure("marker-read", ex); return true; }
            if (raw is null) return false;
            var marker = DataPurgeMarker.Parse(raw);
            try
            {
                // An unreadable marker: the generation of the fresh ledger is unknown, so the stored ledger is kept (never
                // delete data we cannot prove is the old ledger); the rest of the cleanup still runs.
                if (marker is { LedgerDeleted: false })
                {
                    await DeleteLedgerUnlessAsync(marker.Generation);
                    try { await WriteMarkerAsync((marker with { LedgerDeleted = true }).Serialize()); }
                    catch (Exception ex) { LogFailure("marker-progress", ex); }
                }
                await CleanupAsync();
                await ClearMarkerAsync();
                return false;
            }
            catch (Exception ex)
            {
                LogFailure("resume", ex);
                return true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
