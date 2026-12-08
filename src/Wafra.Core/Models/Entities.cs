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
    /// <summary>Unknown top-level keys (kept for forward compatibility).</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class Settings
{
    public string Lang { get; set; } = "ar";
    public string Currency { get; set; } = "JOD";
    /// <summary>Signed Pro entitlement code (WAFRA1-...). Persisted, but only counts after verification (see WafraService.IsPro).</summary>
    public string ProCode { get; set; } = "";
    /// <summary>Runtime cache: the ProCode value that the IEntitlementVerifier accepted in this session. Never serialized.</summary>
    [JsonIgnore] internal string? VerifiedProCode { get; set; }
    public bool Onboarded { get; set; }
    public List<Member> Members { get; set; } = new();
    public string CurrentMemberId { get; set; } = "";
    public GoldPrices GoldPrices { get; set; } = new();
    public DateOnly? GoldPricesUpdated { get; set; }
    public bool OpenOnKeypad { get; set; } = true;
    /// <summary>This device's id (generated once by DefaultState/Migrate). Never merged from other devices.</summary>
    public string DeviceId { get; set; } = "";
    /// <summary>Reserved for the future household sync (unused for now).</summary>
    public string? HouseholdId { get; set; }
    /// <summary>Unknown settings keys written by the UI/prototype (kept as-is).</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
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

/// <summary>Backup / household file envelope: {app:'wafra', version, exported, state}.</summary>
public sealed class WafraBackup
{
    public string App { get; set; } = "wafra";
    public int Version { get; set; } = WafraService.StateVersion;
    public string? Exported { get; set; }
    public WafraState? State { get; set; }
}
