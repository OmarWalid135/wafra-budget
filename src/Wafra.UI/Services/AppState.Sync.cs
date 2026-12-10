using System.Security.Cryptography;
using System.Text;
using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>Hooks for live household sync (Services/Sync/HouseholdSyncService).</summary>
public sealed partial class AppState
{
    /// <summary>Raised at the end of <see cref="ResumeAsync"/> (app back in the foreground).</summary>
    public event Action? Resumed;

    /// <summary>An invite link that arrived as a deep link (wafra://join?k=…): HouseholdPanel asks before joining.</summary>
    public string? PendingInvite { get; set; }

    /// <summary>
    /// Merges a partner's decrypted snapshot (household rules: per-record last write wins, tombstones, idempotent) and saves it.
    /// Silent: no toasts. Returns true when the ledger changed and was saved, false when nothing changed.
    /// Throws <see cref="DomainException"/> (err_merge_version, err_currency, err_backup…) and
    /// <see cref="SyncRetryException"/> when the local state moved on meanwhile or could not be saved (try again later).
    /// </summary>
    public async Task<bool> MergeRemoteAsync(string json)
    {
        if (!Ready || RecoveryError is not null) throw new SyncRetryException();
        var baseRev = _rev; var baseGen = _gen; var baseVersion = _version;
        var draft = WafraJson.Clone(State);
        Core.MergeHousehold(draft, json);
        if (LedgerFingerprint(draft) == LedgerFingerprint(State)) return false;
        if (_version != baseVersion || _rev != baseRev || _gen != baseGen) throw new SyncRetryException();
        if (!await WriteAsync(draft, baseRev, baseGen))
        {
            if (LastSaveFailure == SaveFailure.Conflict) { LastSaveOk = true; LastSaveFailure = null; } // ours only; nothing was written
            throw new SyncRetryException();
        }
        State = draft;
        _version++;
        Saved?.Invoke();
        NotifyChanged();
        return true;
    }

    /// <summary>SHA-256 of the shared ledger only (records + members, gold prices, currency); device-local settings and
    /// list order are ignored. Two phones with the same fingerprint have nothing to exchange.</summary>
    public static string LedgerFingerprint(WafraState s)
    {
        var c = WafraJson.Clone(s);
        var src = c.Settings;
        c.Settings = new Settings
        {
            Lang = "", Currency = src.Currency, Members = src.Members.OrderBy(m => m.Id, StringComparer.Ordinal).ToList(),
            GoldPrices = src.GoldPrices, GoldPricesUpdated = src.GoldPricesUpdated, Notifications = null,
        };
        static List<T> Sort<T>(List<T> l) where T : SyncEntity => l.OrderBy(x => x.Id, StringComparer.Ordinal).ToList();
        c.Categories = Sort(c.Categories); c.Wallets = Sort(c.Wallets); c.Tx = Sort(c.Tx); c.Recurring = Sort(c.Recurring);
        c.Goals = Sort(c.Goals); c.GoalTx = Sort(c.GoalTx); c.Debts = Sort(c.Debts); c.DebtPayments = Sort(c.DebtPayments);
        c.Loans = Sort(c.Loans); c.Assets = Sort(c.Assets); c.SmsSenders = Sort(c.SmsSenders);
        c.PendingCaptures = Sort(c.PendingCaptures); c.CaptureRules = Sort(c.CaptureRules);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(WafraJson.SerializeState(c))));
    }
}

/// <summary>The local ledger changed while a partner snapshot was being merged (or it could not be saved): merge it next round.</summary>
public sealed class SyncRetryException : Exception;
