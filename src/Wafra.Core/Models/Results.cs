namespace Wafra.Core;

public sealed record CategorySpend(string CatId, decimal Spent, decimal Budget, decimal? Pct);
public sealed record SpentTotal(decimal Spent);
public sealed record MemberSpend(string MemberId, decimal Spent);

/// <summary>Month figures, transfers excluded. Same keys as JS monthSummary.</summary>
public sealed record MonthSummary(DateOnly From, DateOnly To, decimal Income, decimal Expense, decimal Net,
    IReadOnlyList<CategorySpend> ByCategory, decimal TotalBudget, decimal BudgetLeft,
    SpentTotal Daily, SpentTotal Monthly, IReadOnlyList<MemberSpend> ByMember)
{
    /// <summary>Income per source this month (see WafraService.IncomeBySource): expected vs. received.</summary>
    public IReadOnlyList<IncomeSourceRow> IncomeBySource { get; init; } = Array.Empty<IncomeSourceRow>();
}

/// <summary>
/// One income source for a month. RecurringId null = income transactions not linked to a source, grouped by (CatId, MemberId).
/// Expected: fixed = Amount × occurrences in the month; variable = Amount (expected per month); unlinked = 0.
/// </summary>
public sealed record IncomeSourceRow(string? RecurringId, string Name, string? CatId, string? MemberId, RecurrenceFreq? Freq,
    bool Variable, decimal Expected, decimal Received, int Occurrences)
{
    /// <summary>The source's first occurrence when it falls after the month's first day (e.g. a salary set up on Dec 9 with payday 1 →
    /// 2027-01-01, so the UI can say "starts 1 Jan"); null otherwise. Occurrences before it are not counted as expected.</summary>
    public DateOnly? StartsOn { get; init; }
}

/// <summary>Setup wizard income row. CatKey: salary | freelance | rental | business | allowance | side | gift | other, or a category id.
/// Day: monthly 1–31; weekly/biweekly 0 = Sunday … 6 = Saturday. Variable: Amount = expected per month.</summary>
public sealed record SetupIncome(string? Name, string CatKey, decimal Amount, int Day, RecurrenceFreq Frequency = RecurrenceFreq.Monthly,
    bool Variable = false, string? WalletId = null, string? MemberId = null);

public sealed record QuickPick(TxType Type, string CatId, decimal Amount);

/// <summary>W28: CatchUpRecurring outcome. Save the state when StateChanged (cursor advanced, rule paused, or something posted).</summary>
public sealed record CatchUpResult(List<PostedRecurring> Posted, bool StateChanged)
{
    public int PostedCount => Posted.Count;
}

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
///   posted {count = distinct rules, occurrences = total posts, names (≤3 rules, "name ×n" when a rule posted n catch-up occurrences), counts (per shown name)}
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
        IncomeCheck = "brief_income_check",
        /// <summary>W07: a recurring rule was paused because an occurrence could not be posted (params.reason = err_* code).</summary>
        RecurringPaused = "brief_recurring_paused";

    public static readonly IReadOnlyList<string> All = new[] { Safe, BillToday, BillTomorrow, BillSoon, DebtLentOverdue,
        DebtLentDue, DebtBorrowedOverdue, DebtBorrowedDue, BudgetOver, BudgetNear, GoalBehind, Posted, RecurringPaused, IncomeCheck };
}

// ================================================================ v4: setup & notifications

/// <summary>Setup-wizard step keys stored in Settings.SetupProgress.</summary>
public static class SetupSteps
{
    public const string Language = "language", Currency = "currency", Wallets = "wallets", Income = "income", Bills = "bills",
        Household = "household", Goal = "goal", Notifications = "notifications";
    public static readonly IReadOnlyList<string> All = new[] { Language, Currency, Wallets, Income, Bills, Household, Goal, Notifications };
}

/// <summary>One Home checklist row. Key ∈ wallets | salary | bills | budget | goal | partner | notifications; i18n title "setup_item_&lt;key&gt;".</summary>
public sealed record SetupChecklistItem(string Key, bool Done, string DeepLink)
{
    public string TitleKey => "setup_item_" + Key;
}

/// <summary>Setup wizard wallet row: Name null/empty → localized default for the kind. Balance = opening balance (signed).</summary>
public sealed record SetupWallet(WalletKind Kind, string? Name, decimal Balance);

/// <summary>
/// Setup wizard bill row. CatKey: a category id or its bare key (rent → cat_rent, bills/internet/phone → cat_bills, subs → cat_subs,
/// loan → cat_loan). A loan row creates an installment Loan and needs Months (installments left, 1–600). Name → the rule's note.
/// </summary>
public sealed record SetupBill(string CatKey, decimal Amount, int Day, string? WalletId = null, string? Name = null, int? Months = null);

/// <summary>
/// One scheduled on-device notification. Key = stable string id (same inputs → same key across calls);
/// Id = stable non-negative int from Key (FNV-1a &amp; 0x7FFFFFFF) for OS plugins; on a collision inside one plan the later item
/// (in plan order) is re-hashed from Key + "#1", "#2", … until unique. FireAt = local wall-clock time (Kind Unspecified).
/// Kind ∈ bill | debt | budget | goal | entry.
/// </summary>
public sealed record NotificationItem(int Id, string Key, DateTime FireAt, string TitleKey, string BodyKey,
    IReadOnlyDictionary<string, object?> Params, string DeepLink, string Kind);

/// <summary>Items sorted by FireAt then Key, at most max.</summary>
public sealed record NotificationPlan(IReadOnlyList<NotificationItem> Items);

/// <summary>i18n keys used by NotificationPlan.</summary>
public static class NotificationKeys
{
    public const string BillTomorrowTitle = "notif_bill_tomorrow_title", BillTomorrowBody = "notif_bill_tomorrow_body",
        BillTodayTitle = "notif_bill_today_title", BillTodayBody = "notif_bill_today_body",
        DebtLentDueTitle = "notif_debt_lent_due_title", DebtLentDueBody = "notif_debt_lent_due_body",
        DebtBorrowedDueTitle = "notif_debt_borrowed_due_title", DebtBorrowedDueBody = "notif_debt_borrowed_due_body",
        DebtLentOverdueTitle = "notif_debt_lent_overdue_title", DebtLentOverdueBody = "notif_debt_lent_overdue_body",
        DebtBorrowedOverdueTitle = "notif_debt_borrowed_overdue_title", DebtBorrowedOverdueBody = "notif_debt_borrowed_overdue_body",
        BudgetNearTitle = "notif_budget_near_title", BudgetNearBody = "notif_budget_near_body",
        BudgetOverTitle = "notif_budget_over_title", BudgetOverBody = "notif_budget_over_body",
        GoalBehindTitle = "notif_goal_behind_title", GoalBehindBody = "notif_goal_behind_body",
        EntryTitle = "notif_entry_title", EntryBody = "notif_entry_body",
        IncomeCheckTitle = "notif_income_check_title", IncomeCheckBody = "notif_income_check_body";
    public static readonly IReadOnlyList<string> All = new[] { BillTomorrowTitle, BillTomorrowBody, BillTodayTitle, BillTodayBody,
        DebtLentDueTitle, DebtLentDueBody, DebtBorrowedDueTitle, DebtBorrowedDueBody, DebtLentOverdueTitle, DebtLentOverdueBody,
        DebtBorrowedOverdueTitle, DebtBorrowedOverdueBody, BudgetNearTitle, BudgetNearBody, BudgetOverTitle, BudgetOverBody,
        GoalBehindTitle, GoalBehindBody, EntryTitle, EntryBody, IncomeCheckTitle, IncomeCheckBody };
}
