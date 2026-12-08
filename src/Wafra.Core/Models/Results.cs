namespace Wafra.Core;

public sealed record CategorySpend(string CatId, decimal Spent, decimal Budget, decimal? Pct);
public sealed record SpentTotal(decimal Spent);
public sealed record MemberSpend(string MemberId, decimal Spent);

/// <summary>Month figures, transfers excluded. Same keys as JS monthSummary.</summary>
public sealed record MonthSummary(DateOnly From, DateOnly To, decimal Income, decimal Expense, decimal Net,
    IReadOnlyList<CategorySpend> ByCategory, decimal TotalBudget, decimal BudgetLeft,
    SpentTotal Daily, SpentTotal Monthly, IReadOnlyList<MemberSpend> ByMember);

public sealed record QuickPick(TxType Type, string CatId, decimal Amount);

/// <summary>A record posted by PostDueRecurring: either a Tx or a GoalTx (goal-kind rules).</summary>
public sealed record PostedRecurring(string Id, DateOnly Date, decimal Amount, Tx? Tx, GoalTx? GoalTx);

public sealed record GoalProgress(decimal Saved, decimal Target, decimal Pct, decimal Remaining, int? MonthsLeft,
    decimal? MonthlyNeeded, GoalStatus Status, decimal? ExpectedByNow, int Milestone)
{
    /// <summary>JS status string: done | on_track | behind | no_deadline.</summary>
    public string StatusKey => Status switch
    {
        GoalStatus.Done => "done", GoalStatus.OnTrack => "on_track", GoalStatus.Behind => "behind", _ => "no_deadline",
    };
}

public sealed record OverdueDebt(string DebtId, string Person, DebtDirection Direction, decimal Outstanding, DateOnly DueDate, int DaysOverdue);
public sealed record DebtsSummary(decimal OwedToMe, decimal IOwe, IReadOnlyList<OverdueDebt> Overdue);

public sealed record NetWorth(decimal Wallets, decimal Assets, decimal Goals, decimal Receivables, decimal Payables, decimal Loans, decimal Total);

/// <summary>
/// Today briefing item. TitleKey is an i18n key (brief_*). Params use the same keys as JS:
///   safe   {amount, currency}
///   bill   {name, catName, amount, currency, date, days, recurringId}
///   debt   {person, amount, currency, date, days, debtId}   (days negative when overdue)
///   budget {catId, name, pct, spent, budget, currency}
///   goal   {goalId, name, saved, expectedByNow, currency}
///   posted {count, names}
///   recurring_paused brief_recurring_paused {name, reason (err_* code), date (the failed occurrence), recurringId}  (C# only, W07)
/// Value types: amounts decimal, days/count int, date DateOnly, names IReadOnlyList&lt;string&gt;, others string.
/// </summary>
public sealed record BriefingItem(BriefingKind Kind, Severity Severity, string TitleKey,
    IReadOnlyDictionary<string, object?> Params, DateOnly Date)
{
    public string KindKey => Kind == BriefingKind.RecurringPaused ? "recurring_paused" : Kind.ToString().ToLowerInvariant();
    public string SeverityKey => Severity.ToString().ToLowerInvariant();
}

public sealed record ImportResult(int Added, int Updated);

public static class BriefingKeys
{
    public const string Safe = "brief_safe", BillToday = "brief_bill_today", BillTomorrow = "brief_bill_tomorrow",
        BillSoon = "brief_bill_soon", DebtLentOverdue = "brief_debt_lent_overdue", DebtLentDue = "brief_debt_lent_due",
        DebtBorrowedOverdue = "brief_debt_borrowed_overdue", DebtBorrowedDue = "brief_debt_borrowed_due",
        BudgetOver = "brief_budget_over", BudgetNear = "brief_budget_near", GoalBehind = "brief_goal_behind", Posted = "brief_posted",
        /// <summary>W07: a recurring rule was paused because an occurrence could not be posted (params.reason = err_* code).</summary>
        RecurringPaused = "brief_recurring_paused";

    public static readonly IReadOnlyList<string> All = new[] { Safe, BillToday, BillTomorrow, BillSoon, DebtLentOverdue,
        DebtLentDue, DebtBorrowedOverdue, DebtBorrowedDue, BudgetOver, BudgetNear, GoalBehind, Posted, RecurringPaused };
}
