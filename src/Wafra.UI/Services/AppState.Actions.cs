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

    /// <summary>CSV (Pro). month = null → all transactions. Adds a BOM so Excel shows Arabic correctly.</summary>
    public async Task ExportCsvAsync(DateOnly? month)
    {
        if (!IsPro) { ShowError(ErrorCodes.ProRequired); return; }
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
    /// <summary>Deletes everything (typed confirmation done by the caller). Keeps the language. The fresh state goes
    /// live only once saved; a failed write keeps the current data and offers Retry for the fresh state.</summary>
    public async Task<ActResult> ResetAllAsync(Func<Task>? onCommitted = null)
    {
        var lang = Lang;
        WafraState fresh;
        try
        {
            fresh = WafraService.Migrate(WafraService.DefaultState(lang));
            fresh.Settings.Lang = lang;
        }
        catch (Exception) { ShowError("err_generic"); return ActResult.Rejected; }
        return await CommitDraftAsync(fresh, async () =>
        {
            LastWalletId = null;
            _ui.Month = MonthStart(Today);
            _toast.Show(_loc["reset_done"]);
            if (onCommitted is not null) await onCommitted();
        });
    }

    /// <summary>Explicit recovery decision: lets the host store overwrite unreadable/blocked data (it keeps a copy).</summary>
    private async Task<bool> ResetStoreAsync()
    {
        if (_store is not IWafraStoreEvents ev) return true;
        try { await ev.ResetAsync(); _rev = 0; return true; } // the key is gone: the next save expects revision 0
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

public sealed partial class AppState
{
    // ------------------------------------------------------------------ pro (W09 / W12)
    /// <summary>Re-checks the stored signed code with Core's verifier (after load / clone). Never throws.</summary>
    private async Task VerifyProQuietAsync(WafraState s)
    {
        try { await Core.VerifyProAsync(s); }
        catch (Exception) { /* stays locked */ }
    }

    /// <summary>Web entitlement "restore": re-verify the stored code and re-render.</summary>
    public async Task VerifyProAsync()
    {
        await VerifyProQuietAsync(State);
        NotifyChanged();
    }

    /// <summary>Web only (CanRedeemCodes): verifies a signed code, stores it and saves. Returns the outcome.</summary>
    public async Task<ActResult> ActivateProAsync(string code)
    {
        if (!_ent.CanRedeemCodes) return ActResult.Rejected;
        try { await Core.ActivateProAsync(State, code); }
        catch (DomainException e) { ShowError(e); return ActResult.Rejected; }
        catch (Exception) { ShowError(ErrorCodes.ProCode); return ActResult.Rejected; }
        return await ActAsync(_ => { }, _loc["pro_unlocked"], kind: ToastKind.Celebrate);
    }
}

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
