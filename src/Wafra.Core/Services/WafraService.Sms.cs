using System.Security.Cryptography;
using System.Text;

namespace Wafra.Core;

/// <summary>IngestSms outcome. Status ∈ ignored_sender | ignored_unparsed | duplicate | pending | auto_added (SmsIngestStatuses).
/// Changed = state was mutated (save it). Notification = show it now (null when nothing to show or notifications are off).</summary>
public sealed record SmsIngestResult(string Status, bool Changed, PendingCapture? Capture, Tx? AutoTx, NotificationItem? Notification)
{
    /// <summary>For status duplicate: the capture already stored for this SMS (any status, possibly deleted), so the UI can show it
    /// and offer "This is a separate payment" (IngestSms with forceSeparate) (W35).</summary>
    public PendingCapture? ExistingCapture { get; init; }
}

public static class SmsIngestStatuses
{
    public const string IgnoredSender = "ignored_sender", IgnoredUnparsed = "ignored_unparsed", Duplicate = "duplicate",
        Pending = "pending", AutoAdded = "auto_added";
}

/// <summary>ApproveCapture result: the created transaction and the remembered rule (if any).</summary>
public sealed record CaptureApproval(Tx Tx, CaptureRule? Rule);

/// <summary>Suggested Jordanian senders for the setup wizard (editable; sender ids are typical display ids, verify on device).</summary>
public sealed record SmsSenderPreset(string SenderId, string DisplayNameEn, string DisplayNameAr, WalletKind Kind);

public static class SmsSenderPresets
{
    public static readonly IReadOnlyList<SmsSenderPreset> All = new SmsSenderPreset[]
    {
        new("ArabBank", "Arab Bank", "البنك العربي", WalletKind.Bank),
        new("HBTF", "Housing Bank", "بنك الإسكان", WalletKind.Bank),
        new("BankAlEtihad", "Bank al Etihad", "بنك الاتحاد", WalletKind.Bank),
        new("CAB", "Cairo Amman Bank", "بنك القاهرة عمان", WalletKind.Bank),
        new("JKB", "Jordan Kuwait Bank", "البنك الأردني الكويتي", WalletKind.Bank),
        new("CliQ", "CliQ", "كليك", WalletKind.Bank),
        new("OrangeMoney", "Orange Money", "أورنج موني", WalletKind.Ewallet),
        new("ZainCash", "Zain Cash", "زين كاش", WalletKind.Ewallet),
    };
}

public sealed partial class WafraService
{
    /// <summary>Sender used for user-shared SMS whose sender is missing or not allowlisted.</summary>
    public const string UnknownSender = "unknown";

    public static class CaptureNotificationKeys
    {
        public const string Title = "notif_capture_title", Body = "notif_capture_body", AutoBody = "notif_capture_auto_body";
        public static readonly IReadOnlyList<string> All = new[] { Title, Body, AutoBody };
    }

    /// <summary>Trim + lowercase (invariant) + collapse whitespace. Used for every sender comparison.</summary>
    public static string NormalizeSender(string? sender) =>
        string.Join(' ', (sender ?? "").Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Normalized sender ids of enabled senders when SMS capture is enabled; otherwise empty.</summary>
    public static IReadOnlyList<string> SmsAllowlist(WafraState s) =>
        !s.Settings.SmsCaptureEnabled ? Array.Empty<string>()
            : Live(s.SmsSenders).Where(x => x.Enabled).Select(x => NormalizeSender(x.SenderId)).Where(x => x.Length > 0).Distinct().ToList();

    private static string ShortHash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];

    private static SmsSender? FindSender(WafraState s, string? sender)
    {
        var n = NormalizeSender(sender);
        return n.Length == 0 ? null : Live(s.SmsSenders).FirstOrDefault(x => NormalizeSender(x.SenderId) == n);
    }

    // ================================================================ senders
    /// <summary>Adds (or updates, when the normalized sender exists) an allowlisted sender. Stable id snd_&lt;hash of normalized sender&gt;.</summary>
    public SmsSender AddSmsSender(WafraState s, string senderId, string? displayName, string walletId, bool enabled = true)
    {
        var n = NormalizeSender(senderId);
        if (n.Length == 0 || n == UnknownSender) throw Fail(ErrorCodes.Capture);
        if (GetWallet(s, walletId) is null) throw Fail(ErrorCodes.Wallet);
        var id = "snd_" + ShortHash(n);
        var name = CleanText(displayName);
        var x = FindAny(s.SmsSenders, id) ?? FindSender(s, senderId);
        if (x is null) return AddRecord(s, s.SmsSenders, new SmsSender { Id = id, SenderId = senderId.Trim(), DisplayName = name.Length > 0 ? name : senderId.Trim(), WalletId = walletId, Enabled = enabled });
        x.Deleted = false; x.SenderId = senderId.Trim(); x.DisplayName = name.Length > 0 ? name : x.DisplayName; x.WalletId = walletId; x.Enabled = enabled;
        Touch(s, x);
        return x;
    }

    public SmsSender UpdateSmsSender(WafraState s, string id, string? displayName = null, string? walletId = null, bool? enabled = null)
    {
        var x = Find(s.SmsSenders, id) ?? throw Fail(ErrorCodes.NotFound);
        if (walletId is not null && GetWallet(s, walletId) is null) throw Fail(ErrorCodes.Wallet);
        if (displayName is not null && CleanText(displayName).Length > 0) x.DisplayName = CleanText(displayName);
        x.WalletId = walletId ?? x.WalletId; x.Enabled = enabled ?? x.Enabled;
        Touch(s, x);
        return x;
    }

    public bool DeleteSmsSender(WafraState s, string id)
    {
        var x = Find(s.SmsSenders, id);
        if (x is null) return false;
        SoftDelete(s, x);
        return true;
    }

    // ================================================================ rules
    private static bool RuleMatches(CaptureRule r, string sender, string merchantKey) =>
        merchantKey.Length > 0 && !string.IsNullOrEmpty(r.MerchantPattern)
        && (string.IsNullOrEmpty(r.Sender) || NormalizeSender(r.Sender) == sender)
        && (r.Match == CaptureMatch.Equals ? merchantKey == r.MerchantPattern : merchantKey.Contains(r.MerchantPattern, StringComparison.Ordinal));

    /// <summary>Best live rule for (sender, merchant) whose category fits the direction: sender-specific first, then equals over contains,
    /// longer pattern, newest, id.</summary>
    public static CaptureRule? BestCaptureRule(WafraState s, string? sender, string? merchant, CaptureDirection direction)
    {
        var key = SmsParser.NormalizeMerchant(merchant); var snd = NormalizeSender(sender);
        var type = direction == CaptureDirection.Debit ? TxType.Expense : TxType.Income;
        return Live(s.CaptureRules)
            .Where(r => RuleMatches(r, snd, key) && GetCategory(s, r.CatId) is { } c && c.Type == type && !c.Archived)
            .OrderByDescending(r => string.IsNullOrEmpty(r.Sender) ? 0 : 1)
            .ThenBy(r => r.Match == CaptureMatch.Equals ? 0 : 1)
            .ThenByDescending(r => r.MerchantPattern.Length)
            .ThenByDescending(r => r.UpdatedAt)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>Changes a rule's mode and/or category.</summary>
    public CaptureRule UpdateCaptureRule(WafraState s, string id, CaptureMode? mode = null, string? catId = null)
    {
        var r = Find(s.CaptureRules, id) ?? throw Fail(ErrorCodes.NotFound);
        if (catId is not null && GetCategory(s, catId) is null) throw Fail(ErrorCodes.Category);
        r.Mode = mode ?? r.Mode; r.CatId = catId ?? r.CatId;
        Touch(s, r);
        return r;
    }

    public bool DeleteCaptureRule(WafraState s, string id)
    {
        var r = Find(s.CaptureRules, id);
        if (r is null) return false;
        SoftDelete(s, r);
        return true;
    }

    // ================================================================ ingest
    /// <summary>
    /// Processes one bank SMS (mutates s; the raw body is never stored). Unless userShared, the sender must be in SmsAllowlist
    /// (SMS capture enabled + an enabled sender) → else ignored_sender. userShared (share sheet / Shortcuts / paste) skips the
    /// allowlist; an unknown or missing sender becomes "unknown" with no wallet. Unparsable / OTP / marketing → ignored_unparsed;
    /// a known fingerprint → duplicate (all three: Changed = false, no notification). Otherwise a PendingCapture (id cap_&lt;hash&gt;)
    /// is stored with the best rule's suggestion; an auto rule (same currency as the ledger, a usable wallet) creates the
    /// transaction at once (Source "sms", CaptureId) → auto_added with an undo link.
    /// </summary>
    public SmsIngestResult IngestSms(WafraState s, string? sender, string body, DateTimeOffset receivedAt, bool userShared = false) =>
        IngestSms(s, sender, body, receivedAt, userShared ? CaptureOrigin.Shared : CaptureOrigin.Receiver);

    /// <summary>
    /// W16: origin-aware ingest. Receiver (Android SMS receiver): allowlist required, auto rules may post, fingerprint includes the
    /// receive instant. Shared / Pasted / Link: no allowlist (unknown or missing sender → "unknown", no wallet), NEVER posts — always
    /// a pending capture (with the rule's suggestion) the user approves; fingerprint = sender|text without time, so the same text
    /// twice is a duplicate. receivedAt is an absolute instant, converted to Clock.LocalZone for dates (W25).
    /// </summary>
    /// <param name="forceSeparate">W35: the user confirmed "This is a separate payment" for a text that matched an existing capture:
    /// stores a new capture with fingerprint SmsParser.SeparateFingerprint(base, n) (n = 2, 3, … the first unused) instead of
    /// returning duplicate. Deterministic, so the same confirmation on two devices merges into one capture.</param>
    public SmsIngestResult IngestSms(WafraState s, string? sender, string body, DateTimeOffset receivedAt, CaptureOrigin origin,
        bool forceSeparate = false)
    {
        var receiver = origin == CaptureOrigin.Receiver;
        var snd = FindSender(s, sender);
        if (receiver && (snd is null || !snd.Enabled || !s.Settings.SmsCaptureEnabled))
            return new(SmsIngestStatuses.IgnoredSender, false, null, null, null);
        if (snd is { Enabled: false }) snd = null;
        var senderId = snd?.SenderId ?? UnknownSender;
        var p = SmsParser.Parse(sender, body, receivedAt, Clock.LocalZone, origin);
        if (p is null) return new(SmsIngestStatuses.IgnoredUnparsed, false, null, null, null);
        var fingerprint = p.Fingerprint;
        var existing = s.PendingCaptures.FirstOrDefault(c => c.Fingerprint == fingerprint);
        if (existing is not null)
        {
            if (!forceSeparate) return new(SmsIngestStatuses.Duplicate, false, null, null, null) { ExistingCapture = existing };
            for (var n = 2; ; n++)
            {
                var f = SmsParser.SeparateFingerprint(p.Fingerprint, n);
                if (s.PendingCaptures.Any(c => c.Fingerprint == f)) continue;
                fingerprint = f;
                break;
            }
        }

        var cap = new PendingCapture
        {
            Id = CaptureIdPrefix + fingerprint[..20], Fingerprint = fingerprint, Reference = p.Reference, Sender = senderId, SenderRef = snd?.Id,
            WalletId = snd is not null && GetWallet(s, snd.WalletId) is not null ? snd.WalletId : null,
            Amount = Money.Round(p.Amount, p.Currency), Currency = p.Currency, Direction = p.Direction, Merchant = p.Merchant,
            CardLast4 = p.CardLast4, Balance = p.Balance is decimal b ? Money.Round(b, p.Currency) : null, OccurredAt = p.OccurredAt,
            Status = CaptureStatus.Pending, Origin = origin,
        };
        var rule = BestCaptureRule(s, senderId, p.Merchant, p.Direction);
        cap.SuggestedCatId = rule?.CatId; cap.RuleId = rule?.Id;
        Tx? tx = null;
        if (receiver && rule is { Mode: CaptureMode.Auto } && string.Equals(cap.Currency, Cur(s), StringComparison.OrdinalIgnoreCase))
        {
            var wallet = GetWallet(s, rule.WalletId)?.Id ?? cap.WalletId;
            if (wallet is not null)
            {
                try
                {
                    tx = UpsertCaptureTx(s, cap, rule.CatId, cap.Amount, wallet,
                        Find(s.Settings.Members, rule.MemberId) is not null ? rule.MemberId : null, cap.Merchant);
                }
                catch (DomainException) { tx = null; }
            }
            if (tx is not null) { cap.Status = CaptureStatus.Auto; cap.TxId = tx.Id; }
        }
        AddRecord(s, s.PendingCaptures, cap);
        var status = tx is null ? SmsIngestStatuses.Pending : SmsIngestStatuses.AutoAdded;
        return new(status, true, cap, tx, CaptureNotification(s, cap, snd, tx, TimeZoneInfo.ConvertTime(receivedAt, Clock.LocalZone)));
    }

    /// <summary>Capture id prefix: a capture id is cap_&lt;first 20 hex chars of its fingerprint&gt; (every origin).</summary>
    public const string CaptureIdPrefix = "cap_";

    /// <summary>W17: the one transaction id a capture can ever produce (auto-post, approval, re-approval after undo):
    /// "tx_" + captureId, i.e. tx_cap_&lt;hash&gt; (deterministic, so the same capture approved on two devices merges to one tx).</summary>
    public static string CaptureTxId(string captureId) => "tx_" + captureId;

    /// <summary>Creates CaptureTxId (tx_cap_&lt;hash&gt;), or resurrects it (same id) when an earlier one was undone/deleted. A live one → err_capture.</summary>
    private Tx UpsertCaptureTx(WafraState s, PendingCapture cap, string catId, decimal amount, string? walletId, string? memberId, string? note)
    {
        var type = cap.Direction == CaptureDirection.Debit ? TxType.Expense : TxType.Income;
        var id = CaptureTxId(cap.Id);
        var date = DateOnly.FromDateTime(cap.OccurredAt.DateTime);
        var old = FindAny(s.Tx, id);
        if (old is null)
            return AddTx(s, new TxInput
            {
                Id = id, Type = type, Amount = amount, CatId = catId, WalletId = walletId, MemberId = memberId, Note = note, Date = date,
                Source = TxSources.Sms, CaptureId = cap.Id,
            })!;
        if (!old.Deleted) throw Fail(ErrorCodes.Capture);
        CheckTypeCat(s, type, catId);
        var a = Amount(s, amount); var w = WalletOrDefault(s, walletId); var m = MemberOrDefault(s, memberId);
        old.Deleted = false; old.Type = type; old.Amount = a; old.CatId = catId; old.WalletId = w; old.ToWalletId = null; old.MemberId = m;
        old.Note = CleanText(note); old.Date = date; old.Source = TxSources.Sms; old.CaptureId = cap.Id; old.RecurringId = null;
        Touch(s, old);
        return old;
    }

    private static NotificationItem? CaptureNotification(WafraState s, PendingCapture cap, SmsSender? snd, Tx? tx, DateTimeOffset at)
    {
        var n = s.Settings.Notifications;
        if (n is null || !n.Enabled || !n.Captures) return null;
        var key = "capture:" + cap.Id;
        var p = new Dictionary<string, object?>
        {
            ["amount"] = cap.Amount, ["currency"] = cap.Currency, ["sender"] = snd?.DisplayName ?? cap.Sender, ["merchant"] = cap.Merchant,
            ["direction"] = cap.Direction == CaptureDirection.Debit ? "debit" : "credit", ["captureId"] = cap.Id,
            ["suggestedCatId"] = cap.SuggestedCatId,
        };
        if (tx is not null) { p["txId"] = tx.Id; p["catId"] = tx.CatId; p["undoLink"] = "wafra://undo-capture/" + tx.Id; }
        return new NotificationItem(NotificationId(key), key, at.DateTime, CaptureNotificationKeys.Title,
            tx is null ? CaptureNotificationKeys.Body : CaptureNotificationKeys.AutoBody, p, "wafra://capture/" + cap.Id, "capture");
    }

    /// <summary>Pending captures, newest first.</summary>
    public static List<PendingCapture> PendingCaptureInbox(WafraState s) =>
        Live(s.PendingCaptures).Where(c => c.Status == CaptureStatus.Pending)
            .OrderByDescending(c => c.OccurredAt).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Creates the transaction for a pending capture (expense for debit, income for credit; Source "sms"; note = merchant unless
    /// given; date = the SMS date). walletId defaults to the capture's (sender's) wallet, then the first wallet. A foreign-currency
    /// capture needs amount (the converted ledger amount) → else err_currency. rememberMode ask/auto stores a merchant rule
    /// (stable id rule_&lt;hash&gt;, any sender) — err_capture when the capture has no merchant. Not pending → err_capture.
    /// </summary>
    public CaptureApproval ApproveCapture(WafraState s, string id, string catId, string? memberId = null, string? note = null,
        CaptureMode? rememberMode = null, decimal? amount = null, string? walletId = null)
    {
        var cap = Find(s.PendingCaptures, id) ?? throw Fail(ErrorCodes.NotFound);
        if (cap.Status != CaptureStatus.Pending) throw Fail(ErrorCodes.Capture);
        var type = cap.Direction == CaptureDirection.Debit ? TxType.Expense : TxType.Income;
        CheckTypeCat(s, type, catId);
        if (amount is null && !string.Equals(cap.Currency, Cur(s), StringComparison.OrdinalIgnoreCase)) throw Fail(ErrorCodes.Currency);
        var key = SmsParser.NormalizeMerchant(cap.Merchant);
        if (rememberMode is not null && key.Length == 0) throw Fail(ErrorCodes.Capture);
        var wallet = walletId ?? (GetWallet(s, cap.WalletId) is not null ? cap.WalletId : null);
        var tx = UpsertCaptureTx(s, cap, catId, amount ?? cap.Amount, wallet, memberId, note ?? cap.Merchant);
        cap.Status = CaptureStatus.Approved; cap.TxId = tx.Id;
        Touch(s, cap);
        CaptureRule? rule = null;
        if (rememberMode is CaptureMode mode)
        {
            var rid = "rule_" + ShortHash(key);
            rule = FindAny(s.CaptureRules, rid);
            if (rule is null)
                rule = AddRecord(s, s.CaptureRules, new CaptureRule { Id = rid, MerchantPattern = key, Match = CaptureMatch.Equals, CatId = catId, MemberId = tx.MemberId, Mode = mode });
            else
            {
                rule.Deleted = false; rule.MerchantPattern = key; rule.Match = CaptureMatch.Equals; rule.Sender = null;
                rule.CatId = catId; rule.MemberId = tx.MemberId; rule.Mode = mode;
                Touch(s, rule);
            }
            if (walletId is not null && walletId != cap.WalletId) { rule.WalletId = walletId; Touch(s, rule); }
        }
        return new CaptureApproval(tx, rule);
    }

    /// <summary>Marks a pending capture dismissed. false when unknown or not pending.</summary>
    public bool DismissCapture(WafraState s, string id)
    {
        var cap = Find(s.PendingCaptures, id);
        if (cap is null || cap.Status != CaptureStatus.Pending) return false;
        cap.Status = CaptureStatus.Dismissed;
        Touch(s, cap);
        return true;
    }

    /// <summary>Undo of an auto-added capture: soft-deletes the transaction and returns the capture to Pending (null when txId is not
    /// an auto-captured transaction).</summary>
    public PendingCapture? UndoAutoCapture(WafraState s, string txId)
    {
        var tx = Find(s.Tx, txId);
        if (tx?.CaptureId is null) return null;
        var cap = Find(s.PendingCaptures, tx.CaptureId);
        if (cap is null || cap.Status != CaptureStatus.Auto || cap.TxId != tx.Id) return null;
        SoftDelete(s, tx);
        cap.Status = CaptureStatus.Pending; cap.TxId = null;
        Touch(s, cap);
        return cap;
    }
}
