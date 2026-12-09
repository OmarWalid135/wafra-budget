using Microsoft.Extensions.Logging;
using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>Cross-screen actions: language, undo, backup/share/import, CSV, reset, recovery.</summary>
public sealed partial class AppState
{
    // ------------------------------------------------------------------ language
    public async Task SetLangAsync(string lang)
    {
        var l = lang == "en" ? "en" : "ar";
        if (State.Settings.Lang == l) return;
        State.Settings.Lang = l;
        Core.RelocalizeDefaultNames(State);
        _version++;
        NotifyChanged();
        // Failure is reported by SaveAsync (error toast); the UI still switches for this session.
        if (Ready && RecoveryError is null) await SaveAsync();
    }

    public Task ToggleLangAsync() => SetLangAsync(Lang == "ar" ? "en" : "ar");

    // ------------------------------------------------------------------ undo
    /// <summary>Undo a just-added transaction (soft delete).</summary>
    public Task UndoAddAsync(string txId) => ActAsync(s => Core.DeleteTx(s, txId), _loc["undone"]);

    /// <summary>Undo a delete: brings the same record back (same id, created, recurringId, wallets).</summary>
    public Task RestoreTxAsync(string txId) => ActAsync(s =>
    {
        var t = WafraService.FindAny(s.Tx, txId);
        if (t is null || !t.Deleted) return;
        t.Deleted = false;
        var now = Core.Clock.Now.ToUniversalTime();
        t.UpdatedAt = now > t.UpdatedAt ? now : t.UpdatedAt.AddTicks(1);
        t.DeviceId = s.Settings.DeviceId;
    }, _loc["undone"]);

    // ------------------------------------------------------------------ files
    /// <summary>Backup / household file through the host's share sheet (or download on the web). Returns success.</summary>
    public async Task<bool> ShareExportAsync(string fileName, bool household)
    {
        string text;
        try { text = Core.ExportJson(State); }
        catch (DomainException e) { ShowError(e); return false; }
        try
        {
            await _platform.ShareFileAsync(fileName, text, "application/json");
            if (household) _toast.Show(_loc["file_saved_send"]);
            return true;
        }
        catch (Exception)
        {
            ShowError("err_generic");
            return false;
        }
    }

    /// <summary>Picks a text file through the host. null = cancelled or unreadable (error toast shown).</summary>
    public async Task<string?> PickTextAsync()
    {
        try
        {
            var text = await _platform.PickTextFileAsync();
            if (text is not null && text.Length > 20 * 1024 * 1024) { ShowError(ErrorCodes.Backup); return null; }
            return text;
        }
        catch (Exception)
        {
            ShowError(ErrorCodes.Backup);
            return null;
        }
    }

    /// <summary>CSV export. month = null → all transactions. Adds a BOM so Excel shows Arabic correctly.</summary>
    public async Task ExportCsvAsync(DateOnly? month)
    {
        try
        {
            string csv;
            if (month is { } m)
            {
                var (from, to) = IsoDate.MonthRange(m);
                csv = WafraService.ToCsv(State, from, to);
            }
            else csv = WafraService.ToCsv(State);
            if (!csv.StartsWith('﻿')) csv = "﻿" + csv;
            var name = "wafra-" + (month is { } mm ? mm.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) : "all") + ".csv";
            await _platform.ShareFileAsync(name, csv, "text/csv");
            _toast.Show(_loc["csv_saved"]);
        }
        catch (DomainException e) { ShowError(e); }
        catch (Exception) { ShowError("err_generic"); }
    }

    // ------------------------------------------------------------------ reset & recovery
    /// <summary>W71: true while an interrupted Delete all data still has cleanup to finish (retried on the next start).</summary>
    public bool CleanupPending { get; private set; }

    /// <summary>
    /// Deletes everything (typed confirmation done by the caller). Keeps the language. W64: the host purge
    /// (<see cref="IDeviceDataPurge"/>) first erases every Wafra-controlled copy on the device; then the fresh ledger (a new
    /// generation, W70) is written as a first-run save.
    /// <para>W71: once the purge has deleted the ledger the old data is gone, so the fresh state is installed in the UI
    /// whatever happens next (also when some cleanup failed, or the fresh save fails: Retry saves the FRESH state). Writes of
    /// the old state are refused (new generation; the purge holds the save lock). The result tells the cases apart:
    /// <list type="bullet">
    /// <item><see cref="ActResult.Rejected"/>: nothing was deleted, nothing changed ("reset_unchanged").</item>
    /// <item><see cref="ResetResult.CleanupPending"/>: the data was deleted, some leftover cleanup finishes on the next start
    /// ("reset_partial").</item>
    /// <item>Otherwise everything was deleted ("reset_done"); Act says whether the fresh ledger was saved.</item>
    /// </list></para>
    /// </summary>
    public async Task<ResetResult> ResetAllAsync(Func<Task>? onCommitted = null)
    {
        var lang = Lang;
        WafraState fresh;
        try
        {
            fresh = WafraService.Migrate(WafraService.DefaultState(lang));
            fresh.Settings.Lang = lang;
        }
        catch (Exception) { ShowError("err_generic"); return new(ActResult.Rejected, false); }

        if (_purge is null || _purge is NoOpDeviceDataPurge)
        {
            // No host purge (tests / default): overwrite the ledger in place (same generation, next revision).
            var act = await CommitDraftAsync(fresh, async () =>
            {
                LastWalletId = null;
                _ui.Month = MonthStart(Today);
                _toast.Show(_loc["reset_done"]);
                if (onCommitted is not null) await onCommitted();
            });
            return new(act, false);
        }

        var gen = StoreGeneration.New();
        bool pending;
        await _saveLock.WaitAsync();
        try
        {
            try { pending = await _purge.PurgeAsync(gen) == DataPurgeOutcome.CleanupPending; }
            catch (DataPurgeNotStartedException ex)
            {
                _logger?.LogWarning("Delete all data: nothing deleted ({Type})", ex.InnerException?.GetType().Name ?? ex.GetType().Name);
                ShowError("reset_unchanged");
                return new(ActResult.Rejected, false);
            }
            catch (Exception ex)
            {
                // A purge that failed in an unknown place: assume the ledger may be gone (never keep showing it).
                _logger?.LogWarning("Delete all data: purge failed ({Type})", ex.GetType().Name);
                pending = true;
            }
            // The old ledger is gone: install the fresh state NOW, bound to the new generation (first-run save expected).
            State = fresh;
            _rev = 0;
            _gen = gen;
            _version++;
            CleanupPending = pending;
            RecoveryError = null;
        }
        finally { _saveLock.Release(); }

        LastWalletId = null;
        _ui.Month = MonthStart(Today);
        var saved = await SaveAsync(toastOnFail: true); // failure: error toast with Retry (re-saves the fresh state)
        NotifyChanged();
        if (saved)
        {
            if (pending) _toast.Show(_loc["reset_partial"]);
            else _toast.Show(_loc["reset_done"]);
        }
        if (onCommitted is not null) await onCommitted(); // the fresh state is live either way
        return new(saved ? ActResult.Saved : ActResult.AppliedNotSaved, pending);
    }

    /// <summary>Explicit recovery decision: lets the host store overwrite unreadable/blocked data (it keeps a copy).</summary>
    private async Task<bool> ResetStoreAsync()
    {
        if (_store is not IWafraStoreEvents ev) return true;
        try { await ev.ResetAsync(); _rev = 0; _gen = StoreGeneration.New(); return true; } // the key is gone: the next save expects revision 0 (W70: new ledger)
        catch (Exception) { ShowError("err_storage"); return false; }
    }

    /// <summary>Recovery screen: restore a backup into a fresh state (validated first; nothing written on a bad file).</summary>
    public async Task<ActResult> RestoreFromRecoveryAsync(string json)
    {
        WafraState fresh;
        ImportResult res;
        try
        {
            fresh = WafraService.Migrate(WafraService.DefaultState(Lang));
            res = Core.ImportJson(fresh, json);
            fresh.Settings.Onboarded = true;
        }
        catch (DomainException e) { ShowError(e); return ActResult.Rejected; }
        catch (Exception) { ShowError(ErrorCodes.Backup); return ActResult.Rejected; }
        if (!await ResetStoreAsync()) return ActResult.Rejected;
        return await CommitDraftAsync(fresh, () =>
        {
            RecoveryError = null;
            NotifyChanged();
            _toast.Show(_loc.T("backup_restored", ("added", res.Added), ("updated", res.Updated)));
            return Task.CompletedTask;
        });
    }

    /// <summary>Recovery screen: start fresh (two-tap confirmed by the caller). Overwrites the unreadable data.</summary>
    public async Task<ActResult> StartFreshAsync()
    {
        var fresh = WafraService.Migrate(WafraService.DefaultState(Lang));
        if (!await ResetStoreAsync()) return ActResult.Rejected;
        return await CommitDraftAsync(fresh, () =>
        {
            RecoveryError = null;
            NotifyChanged();
            return Task.CompletedTask;
        });
    }
}

/// <summary>W71: outcome of Delete all data. <see cref="Act"/> = <see cref="ActResult.Rejected"/> means nothing was deleted.
/// <see cref="CleanupPending"/>: the data was deleted but some cleanup finishes on the next start.</summary>
public readonly record struct ResetResult(ActResult Act, bool CleanupPending);

public sealed partial class AppState
{
    // ------------------------------------------------------------------ v4: tour / setup
    /// <summary>Guided tour finished or skipped (persisted; the tour no longer starts by itself).</summary>
    public async Task MarkTourDoneAsync()
    {
        if (State.Settings.TourDone) return;
        await ActAsync(s => s.Settings.TourDone = true);
    }

    /// <summary>Home setup checklist "Hide".</summary>
    public Task<ActResult> DismissChecklistAsync() => ActAsync(s => s.Settings.ChecklistDismissed = true);
}
