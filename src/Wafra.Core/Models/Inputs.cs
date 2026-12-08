namespace Wafra.Core;

/// <summary>
/// "Set this field" marker for patches where null is a meaningful value (clearing a deadline, remainingCount = forever).
/// default(Opt) = not set. Implicit from T: <c>patch.Deadline = null;</c> clears, <c>patch.Deadline = date;</c> sets.
/// </summary>
public readonly struct Opt<T>
{
    public bool IsSet { get; }
    public T Value { get; }
    public Opt(T value) { IsSet = true; Value = value; }
    public static implicit operator Opt<T>(T value) => new(value);
    public static Opt<T> Unset => default;
}

// Inputs mirror the JS input objects. null = "not given" (JS undefined). Amounts are decimals: convert
// user text with WafraService.ParseAmount / EvalExpr first.

public sealed class TxInput
{
    /// <summary>Optional id: adding the same id twice returns null (idempotent).</summary>
    public string? Id { get; set; }
    public TxType Type { get; set; } = TxType.Expense;
    public decimal Amount { get; set; }
    public string? CatId { get; set; }
    public string? Note { get; set; }
    /// <summary>Default: today.</summary>
    public DateOnly? Date { get; set; }
    /// <summary>Default: first active wallet. For transfers: the source wallet.</summary>
    public string? WalletId { get; set; }
    /// <summary>Transfers only.</summary>
    public string? ToWalletId { get; set; }
    /// <summary>Default: Settings.CurrentMemberId.</summary>
    public string? MemberId { get; set; }
    public string? RecurringId { get; set; }
    /// <summary>TxSources value; default "recurring" when RecurringId is set, else "manual".</summary>
    public string? Source { get; set; }
    public string? CaptureId { get; set; }
    /// <summary>Variable-income occurrence confirmed (only with RecurringId; see LogVariableIncome).</summary>
    public DateOnly? Occurrence { get; set; }
}

/// <summary>null = unchanged.</summary>
public sealed class TxPatch
{
    public TxType? Type { get; set; }
    public decimal? Amount { get; set; }
    public string? CatId { get; set; }
    public string? Note { get; set; }
    public DateOnly? Date { get; set; }
    public string? WalletId { get; set; }
    public string? ToWalletId { get; set; }
    /// <summary>"" = current member.</summary>
    public string? MemberId { get; set; }
}

public sealed class TransferInput
{
    public string? Id { get; set; }
    public string FromWalletId { get; set; } = "";
    public string ToWalletId { get; set; } = "";
    public decimal Amount { get; set; }
    public DateOnly? Date { get; set; }
    public string? Note { get; set; }
    public string? MemberId { get; set; }
}

public sealed class WalletInput
{
    public string Name { get; set; } = "";
    public WalletKind Kind { get; set; } = WalletKind.Cash;
    /// <summary>Signed.</summary>
    public decimal? OpeningBalance { get; set; }
    public string? Icon { get; set; }
}

public sealed class WalletPatch
{
    public string? Name { get; set; }
    public WalletKind? Kind { get; set; }
    public string? Icon { get; set; }
    public decimal? OpeningBalance { get; set; }
}

public sealed class RecurringInput
{
    public string? Id { get; set; }
    public RecurringKind Kind { get; set; } = RecurringKind.Tx;
    public TxType? Type { get; set; }
    public decimal Amount { get; set; }
    public string? CatId { get; set; }
    public string? Note { get; set; }
    public RecurrenceFreq? Freq { get; set; }
    /// <summary>Default: StartDate's day (monthly) or weekday (weekly).</summary>
    public int? Day { get; set; }
    /// <summary>Default: today. nextDate = first occurrence ≥ StartDate.</summary>
    public DateOnly? StartDate { get; set; }
    public string? WalletId { get; set; }
    public string? MemberId { get; set; }
    /// <summary>Goal-kind only.</summary>
    public string? GoalId { get; set; }
    /// <summary>null = forever.</summary>
    public int? RemainingCount { get; set; }
    public string? LoanId { get; set; }
    /// <summary>Biweekly: a date the schedule passes through (default: the first Day-weekday ≥ StartDate). Weekly: optional.</summary>
    public DateOnly? Anchor { get; set; }
    /// <summary>Income only: variable/irregular source (Amount = expected per month, never auto-posted).</summary>
    public bool Variable { get; set; }
}

public sealed class RecurringPatch
{
    public TxType? Type { get; set; }
    public decimal? Amount { get; set; }
    public string? CatId { get; set; }
    public string? Note { get; set; }
    public RecurrenceFreq? Freq { get; set; }
    public int? Day { get; set; }
    public bool? Active { get; set; }
    public string? WalletId { get; set; }
    public string? MemberId { get; set; }
    /// <summary>Set to null = forever.</summary>
    public Opt<int?> RemainingCount { get; set; }
    public DateOnly? Anchor { get; set; }
    public bool? Variable { get; set; }
}

public sealed class GoalInput
{
    public string Name { get; set; } = "";
    public string? Icon { get; set; }
    public decimal Target { get; set; }
    public DateOnly? Deadline { get; set; }
    public string? WalletId { get; set; }
    /// <summary>&gt; 0 creates a monthly goal-recurring deposit.</summary>
    public decimal? AutoMonthly { get; set; }
    public int? AutoDay { get; set; }
}

public sealed class GoalPatch
{
    public string? Name { get; set; }
    public string? Icon { get; set; }
    public decimal? Target { get; set; }
    /// <summary>null clears.</summary>
    public Opt<DateOnly?> Deadline { get; set; }
    /// <summary>null/"" clears.</summary>
    public Opt<string?> WalletId { get; set; }
    public bool? Archived { get; set; }
    /// <summary>null/0 removes the auto-saving rule.</summary>
    public Opt<decimal?> AutoMonthly { get; set; }
}

public sealed class DebtInput
{
    public string Person { get; set; } = "";
    public string? Phone { get; set; }
    public DebtDirection? Direction { get; set; }
    public decimal Amount { get; set; }
    public DateOnly? Date { get; set; }
    public DateOnly? DueDate { get; set; }
    public string? Note { get; set; }
    public string? WalletId { get; set; }
}

/// <summary>Asset add/update. null = not given/unchanged.</summary>
public sealed class AssetInput
{
    public AssetKind? Kind { get; set; }
    public string? Name { get; set; }
    public decimal? Grams { get; set; }
    public int? Karat { get; set; }
    public decimal? Value { get; set; }
    public decimal? PurchaseValue { get; set; }
    public DateOnly? Date { get; set; }
    public string? Note { get; set; }
}

public sealed class GoldPricesInput
{
    public decimal? K24 { get; set; }
    public decimal? K21 { get; set; }
    public decimal? K18 { get; set; }
}

public sealed class LoanInput
{
    public string Name { get; set; } = "";
    public string? Lender { get; set; }
    public decimal MonthlyPayment { get; set; }
    public int TotalMonths { get; set; }
    public DateOnly? StartDate { get; set; }
    public string? WalletId { get; set; }
    /// <summary>null = installments dated before today are assumed already paid.</summary>
    public int? PaidInstallments { get; set; }
}
