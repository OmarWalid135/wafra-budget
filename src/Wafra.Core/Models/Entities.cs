using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wafra.Core;

/// <summary>
/// Sync metadata shared by every record (household sync, per-record last-write-wins).
/// Records from JS backups have no metadata: UpdatedAt = MinValue, DeviceId = "", Deleted = false.
/// </summary>
public abstract class SyncEntity
{
    public string Id { get; set; } = "";
    /// <summary>UTC time of the last local mutation (LWW key).</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.MinValue;
    /// <summary>Settings.DeviceId of the device that made the last mutation (LWW tie-break, ordinal).</summary>
    public string DeviceId { get; set; } = "";
    /// <summary>Soft delete (tombstone). Every query/summary ignores deleted records. See WafraService.Purge.</summary>
    public bool Deleted { get; set; }
    internal T CloneAs<T>() where T : SyncEntity => (T)MemberwiseClone();
}

public sealed class WafraState
{
    public int Version { get; set; } = WafraService.StateVersion;
    public Settings Settings { get; set; } = new();
    public List<Category> Categories { get; set; } = new();
    public List<Wallet> Wallets { get; set; } = new();
    public List<Tx> Tx { get; set; } = new();
    public List<Recurring> Recurring { get; set; } = new();
    public List<Goal> Goals { get; set; } = new();
    public List<GoalTx> GoalTx { get; set; } = new();
    public List<Debt> Debts { get; set; } = new();
    public List<DebtPayment> DebtPayments { get; set; } = new();
    public List<Loan> Loans { get; set; } = new();
    public List<Asset> Assets { get; set; } = new();
    /// <summary>Bank SMS sender allowlist (each sender maps to a wallet).</summary>
    public List<SmsSender> SmsSenders { get; set; } = new();
    /// <summary>Parsed bank SMS (never the raw text) awaiting / after review.</summary>
    public List<PendingCapture> PendingCaptures { get; set; } = new();
    /// <summary>Learned merchant → category rules.</summary>
    public List<CaptureRule> CaptureRules { get; set; } = new();
    /// <summary>Unknown top-level keys (kept for forward compatibility).</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class Settings
{
    public string Lang { get; set; } = "ar";
    public string Currency { get; set; } = "JOD";
    public bool Onboarded { get; set; }
    public List<Member> Members { get; set; } = new();
    public string CurrentMemberId { get; set; } = "";
    public GoldPrices GoldPrices { get; set; } = new();
    public DateOnly? GoldPricesUpdated { get; set; }
    public bool OpenOnKeypad { get; set; } = true;
    /// <summary>Bank SMS capture master switch (off by default; see WafraService.SmsAllowlist).</summary>
    public bool SmsCaptureEnabled { get; set; }
    /// <summary>This device's id (generated once by DefaultState/Migrate). Never merged from other devices.</summary>
    public string DeviceId { get; set; } = "";
    /// <summary>Reserved for the future household sync (unused for now).</summary>
    public string? HouseholdId { get; set; }
    /// <summary>v4: completed setup-wizard step keys (see SetupSteps), in completion order.</summary>
    public List<string> SetupProgress { get; set; } = new();
    /// <summary>v4: the coach-mark tour was finished or skipped.</summary>
    public bool TourDone { get; set; }
    /// <summary>v4: the Home setup checklist card was dismissed.</summary>
    public bool ChecklistDismissed { get; set; }
    /// <summary>v4: on-device reminder settings (null only in un-migrated data; Migrate fills the defaults).</summary>
    public NotificationSettings? Notifications { get; set; } = new();
    /// <summary>Unknown settings keys written by the UI/prototype (kept as-is).</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>v4 on-device reminder settings. Times are local wall-clock times ("HH:mm" in JSON).</summary>
public sealed class NotificationSettings
{
    /// <summary>Master toggle (hosts additionally need the OS permission).</summary>
    public bool Enabled { get; set; } = true;
    public bool Bills { get; set; } = true;
    public bool Debts { get; set; } = true;
    public bool Budget { get; set; } = true;
    public bool Goals { get; set; } = true;
    /// <summary>Type toggle for the "log your spending" entry reminders (EntryReminders).</summary>
    public bool DailyNudge { get; set; } = true;
    /// <summary>"Did you receive &lt;variable income&gt;?" reminders.</summary>
    public bool Income { get; set; } = true;
    /// <summary>"New bank SMS captured" notifications returned by IngestSms.</summary>
    public bool Captures { get; set; } = true;
    /// <summary>Time of day for bill / debt / budget / goal reminders.</summary>
    public TimeOnly ReminderTime { get; set; } = new(9, 0);
    /// <summary>Quiet hours [QuietStart, QuietEnd), may wrap midnight; equal values = no quiet hours. Items inside move to QuietEnd.</summary>
    public TimeOnly QuietStart { get; set; } = new(22, 30);
    public TimeOnly QuietEnd { get; set; } = new(7, 30);
    /// <summary>"Log your spending" reminders (max WafraService.MaxEntryReminders). null = not set yet: Migrate fills one at 21:00
    /// (or the legacy nudgeTime); NotificationPlan treats null as that default.</summary>
    public List<EntryReminder>? EntryReminders { get; set; }
    /// <summary>Unknown keys (e.g. the legacy "nudgeTime", which Migrate maps into EntryReminders).</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A "log your spending" reminder that fires on Days at Time (local).</summary>
public sealed class EntryReminder
{
    /// <summary>Stable id (presets: er_lunch / er_work / er_evening; custom: er_&lt;uid&gt;). Part of every notification id.</summary>
    public string Id { get; set; } = "";
    public TimeOnly Time { get; set; } = new(21, 0);
    /// <summary>Weekdays it fires on (JSON numbers 0 = Sunday … 6 = Saturday); default all 7.</summary>
    public List<DayOfWeek> Days { get; set; } = EntryReminderPresets.AllDays.ToList();
    public bool Enabled { get; set; } = true;
    /// <summary>Optional user label (null = use the preset's i18n label or the time).</summary>
    public string? Label { get; set; }
}

/// <summary>Built-in entry-reminder presets. LabelKey is an i18n key.</summary>
public sealed record EntryReminderPreset(string Id, TimeOnly Time, string LabelKey)
{
    public EntryReminder ToReminder() => new() { Id = Id, Time = Time, Days = EntryReminderPresets.AllDays.ToList(), Enabled = true };
}

public static class EntryReminderPresets
{
    public static readonly IReadOnlyList<DayOfWeek> AllDays = Enum.GetValues<DayOfWeek>();
    public static readonly EntryReminderPreset AfterLunch = new("er_lunch", new TimeOnly(14, 30), "entry_preset_lunch");
    public static readonly EntryReminderPreset AfterWork = new("er_work", new TimeOnly(18, 0), "entry_preset_work");
    public static readonly EntryReminderPreset Evening = new("er_evening", new TimeOnly(21, 0), "entry_preset_evening");
    public static readonly IReadOnlyList<EntryReminderPreset> All = new[] { AfterLunch, AfterWork, Evening };
}

/// <summary>Per-gram gold prices in the app currency. JSON keys "24", "21", "18" (JS-compatible).</summary>
public sealed class GoldPrices
{
    [JsonPropertyName("24")] public decimal K24 { get; set; }
    [JsonPropertyName("21")] public decimal K21 { get; set; }
    [JsonPropertyName("18")] public decimal K18 { get; set; }

    public decimal this[int karat] => karat switch { 24 => K24, 21 => K21, 18 => K18, _ => 0m };
    public GoldPrices Clone() => new() { K24 = K24, K21 = K21, K18 = K18 };
}

public sealed class Member : SyncEntity
{
    public string Name { get; set; } = "";
}

/// <summary>Bilingual text. JSON: {"en": "...", "ar": "..."}; a plain JSON string is also accepted (both languages).</summary>
public sealed class LocalizedText
{
    public string? En { get; set; }
    public string? Ar { get; set; }
    public LocalizedText() { }
    public LocalizedText(string? en, string? ar) { En = en; Ar = ar; }
    /// <summary>JS: name[lang] || name.en || name.ar || ''.</summary>
    public string Get(string? lang)
    {
        var v = lang == "en" ? En : lang == "ar" ? Ar : null;
        if (!string.IsNullOrEmpty(v)) return v;
        if (!string.IsNullOrEmpty(En)) return En;
        return Ar ?? "";
    }
    public override string ToString() => Get("en");
}

public sealed class Category : SyncEntity
{
    public TxType Type { get; set; }
    public LocalizedText Name { get; set; } = new();
    public string? Icon { get; set; }
    /// <summary>Monthly budget, 0 = none.</summary>
    public decimal Budget { get; set; }
    /// <summary>daily | monthly (null only in un-migrated v1 data).</summary>
    public CategoryKind? Kind { get; set; }
    public bool Archived { get; set; }
}

public sealed class Wallet : SyncEntity
{
    public string Name { get; set; } = "";
    public WalletKind Kind { get; set; }
    public decimal OpeningBalance { get; set; }
    public string? Icon { get; set; }
    public bool Archived { get; set; }
}

public sealed class Tx : SyncEntity
{
    public TxType Type { get; set; }
    public decimal Amount { get; set; }
    /// <summary>null for transfers.</summary>
    public string? CatId { get; set; }
    public string WalletId { get; set; } = "";
    /// <summary>Transfers only.</summary>
    public string? ToWalletId { get; set; }
    public string? MemberId { get; set; }
    public string? Note { get; set; } = "";
    public DateOnly Date { get; set; }
    /// <summary>ISO-8601 UTC timestamp string (JS toISOString format), kept as a string for lossless round-trips.</summary>
    public string? Created { get; set; }
    public string? RecurringId { get; set; }
    /// <summary>"manual" | "sms" | "recurring" | "mcp" (TxSources); null in data written before v4.</summary>
    public string? Source { get; set; }
    /// <summary>PendingCapture id when the transaction came from a bank SMS.</summary>
    public string? CaptureId { get; set; }
    /// <summary>The variable-income occurrence this check-in confirms (W32; with RecurringId). Set by LogVariableIncome and, for
    /// check-ins logged before occurrence ids existed, by Migrate. Ids never change (merge stability).</summary>
    public DateOnly? Occurrence { get; set; }
}

public static class TxSources
{
    public const string Manual = "manual", Sms = "sms", Recurring = "recurring", Mcp = "mcp";
    public static readonly IReadOnlyList<string> All = new[] { Manual, Sms, Recurring, Mcp };
}

/// <summary>An allowlisted bank SMS sender id ("ArabBank", "HBTF", …) mapped to a wallet.</summary>
public sealed class SmsSender : SyncEntity
{
    /// <summary>The SMS sender id as the phone shows it; matched case-insensitively ignoring spaces/punctuation.</summary>
    public string SenderId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string WalletId { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

/// <summary>A parsed bank SMS. The raw text is never stored: only these fields + the fingerprint (dedupe).</summary>
public sealed class PendingCapture : SyncEntity
{
    /// <summary>SHA-256 hex of sender|body|receivedAt (see SmsParser.Fingerprint).</summary>
    public string Fingerprint { get; set; } = "";
    /// <summary>Sender id as received.</summary>
    public string Sender { get; set; } = "";
    /// <summary>SmsSender record id (null for user-shared SMS from an unknown sender).</summary>
    public string? SenderRef { get; set; }
    /// <summary>The sender's wallet; null when the sender is unknown (user-shared) — chosen on approval.</summary>
    public string? WalletId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "JOD";
    public CaptureDirection Direction { get; set; }
    public string? Merchant { get; set; }
    public string? CardLast4 { get; set; }
    public decimal? Balance { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public CaptureStatus Status { get; set; }
    public CaptureOrigin Origin { get; set; }
    /// <summary>Bank reference / transaction number from the SMS, when present (W35).</summary>
    public string? Reference { get; set; }
    public string? SuggestedCatId { get; set; }
    /// <summary>Rule that produced the suggestion / auto-add.</summary>
    public string? RuleId { get; set; }
    /// <summary>The transaction created on approval or auto-add.</summary>
    public string? TxId { get; set; }
}

/// <summary>Learned rule: a normalized merchant (optionally for one sender) → category (+ wallet/member), ask or auto.</summary>
public sealed class CaptureRule : SyncEntity
{
    /// <summary>null = any sender; otherwise a sender id (normalized compare).</summary>
    public string? Sender { get; set; }
    /// <summary>Normalized merchant (SmsParser.NormalizeMerchant).</summary>
    public string MerchantPattern { get; set; } = "";
    public CaptureMatch Match { get; set; } = CaptureMatch.Equals;
    public string CatId { get; set; } = "";
    public string? WalletId { get; set; }
    public string? MemberId { get; set; }
    public CaptureMode Mode { get; set; } = CaptureMode.Ask;
}

public sealed class Recurring : SyncEntity
{
    public RecurringKind Kind { get; set; }
    /// <summary>null for goal-kind rules.</summary>
    public TxType? Type { get; set; }
    public decimal Amount { get; set; }
    public string? CatId { get; set; }
    public string? Note { get; set; } = "";
    public RecurrenceFreq Freq { get; set; }
    /// <summary>Monthly: anchor day 1–31 (clamped per month). Weekly: 0 = Sunday … 6 = Saturday.</summary>
    public int Day { get; set; }
    public string WalletId { get; set; } = "";
    public string? MemberId { get; set; }
    public DateOnly NextDate { get; set; }
    /// <summary>null = forever; installments decrement and the rule deactivates at 0.</summary>
    public int? RemainingCount { get; set; }
    public bool Active { get; set; } = true;
    public string? GoalId { get; set; }
    public string? LoanId { get; set; }
    /// <summary>Biweekly (required) / weekly (optional): a date the schedule passes through; occurrences are Anchor ± 14·k.</summary>
    public DateOnly? Anchor { get; set; }
    /// <summary>First scheduled occurrence (set on creation; moved while the rule has not started yet). Occurrences before it are not
    /// "expected" (IncomeBySource, variable-income checks). null for rules created before v4.</summary>
    public DateOnly? StartsOn { get; set; }
    /// <summary>Variable/irregular income (freelance…): Amount = expected per month; never auto-posted. On each occurrence the
    /// briefing/notifications ask "did you receive it?" and WafraService.LogVariableIncome records the actual amount.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Variable { get; set; }
    /// <summary>Set (with Active = false) when an occurrence could not be posted: the err_* code (e.g. err_wallet). NextDate stays on the failed occurrence. Cleared on re-activation.</summary>
    public string? PausedReason { get; set; }
}

public sealed class Goal : SyncEntity
{
    public string Name { get; set; } = "";
    public string? Icon { get; set; }
    public decimal Target { get; set; }
    public DateOnly? Deadline { get; set; }
    /// <summary>ISO-8601 UTC timestamp string; its LOCAL date is the goal start for status/expectedByNow.</summary>
    public string? Created { get; set; }
    public bool Archived { get; set; }
    public string? WalletId { get; set; }
    public decimal? AutoMonthly { get; set; }
}

public sealed class GoalTx : SyncEntity
{
    public string GoalId { get; set; } = "";
    /// <summary>+ deposit, − withdraw.</summary>
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    public string? Note { get; set; } = "";
    public string? WalletId { get; set; }
    public string? RecurringId { get; set; }
    public string? Created { get; set; }
}

public sealed class Debt : SyncEntity
{
    public string Person { get; set; } = "";
    public string? Phone { get; set; } = "";
    public DebtDirection Direction { get; set; }
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    public DateOnly? DueDate { get; set; }
    public string? Note { get; set; } = "";
    public string? WalletId { get; set; }
    public bool Closed { get; set; }
}

public sealed class DebtPayment : SyncEntity
{
    public string DebtId { get; set; } = "";
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    public string? WalletId { get; set; }
}

public sealed class Loan : SyncEntity
{
    public string Name { get; set; } = "";
    public string? Lender { get; set; } = "";
    public decimal MonthlyPayment { get; set; }
    public int TotalMonths { get; set; }
    public DateOnly StartDate { get; set; }
    public string? WalletId { get; set; }
    public string? CatId { get; set; } = "cat_loan";
    public string RecurringId { get; set; } = "";
}

public sealed class Asset : SyncEntity
{
    public AssetKind Kind { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Gold only.</summary>
    public decimal? Grams { get; set; }
    /// <summary>Gold only: 24 | 21 | 18.</summary>
    public int? Karat { get; set; }
    /// <summary>Property/vehicle/other: user-estimated current value.</summary>
    public decimal? Value { get; set; }
    public decimal? PurchaseValue { get; set; }
    public DateOnly? Date { get; set; }
    public string? Note { get; set; } = "";
}

/// <summary>Backup / household file envelope: {app:'wafra', version, exported, hashSchema, state}. version is the ENVELOPE
/// version (WafraService.EnvelopeVersion), not the state schema (state.version = WafraService.StateVersion).</summary>
public sealed class WafraBackup
{
    public string App { get; set; } = "wafra";
    public int Version { get; set; } = WafraService.EnvelopeVersion;
    public string? Exported { get; set; }
    /// <summary>W56: the ContentHash schema of the exporting build (WafraService.HashSchemaVersion). Household merge refuses a
    /// payload whose hashSchema is missing or different (err_merge_version); restore accepts any.</summary>
    public int? HashSchema { get; set; }
    public WafraState? State { get; set; }
}
