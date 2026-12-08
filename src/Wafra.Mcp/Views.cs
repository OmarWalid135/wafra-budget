using Wafra.Core;

namespace Wafra.Mcp;

/// <summary>Projections of Wafra records into the JSON the assistant sees (names resolved, phone numbers never included).</summary>
public static class Views
{
    static string Name(WafraState s, string? catId, string lang) => WafraService.CategoryName(s, catId, lang);
    static string? WalletName(WafraState s, string? id) => string.IsNullOrEmpty(id) ? null : WafraService.FindAny(s.Wallets, id)?.Name;
    public static string? MemberName(WafraState s, string? id)
    {
        var mid = string.IsNullOrEmpty(id) ? s.Settings.CurrentMemberId : id;
        return WafraService.FindAny(s.Settings.Members, mid)?.Name;
    }

    public static object Tx(WafraState s, Tx t, string lang) => new
    {
        id = t.Id,
        date = t.Date,
        type = t.Type,
        amount = t.Amount,
        categoryId = t.CatId,
        category = t.Type == TxType.Transfer ? null : Name(s, t.CatId, lang),
        walletId = t.WalletId,
        wallet = WalletName(s, t.WalletId),
        toWalletId = t.ToWalletId,
        toWallet = WalletName(s, t.ToWalletId),
        memberId = t.MemberId,
        member = MemberName(s, t.MemberId),
        note = string.IsNullOrEmpty(t.Note) ? null : t.Note,
        recurringId = t.RecurringId,
        source = t.Source,
    };

    public static object Wallet(WafraState s, Wallet w) => new
    {
        id = w.Id,
        name = w.Name,
        kind = w.Kind,
        balance = WafraService.WalletBalance(s, w.Id),
        openingBalance = w.OpeningBalance,
        archived = w.Archived,
    };

    public static object Category(Category c) => new
    {
        id = c.Id,
        key = c.Id.StartsWith("cat_", StringComparison.Ordinal) ? c.Id[4..] : c.Id,
        nameEn = c.Name?.En,
        nameAr = c.Name?.Ar,
        icon = c.Icon,
        type = c.Type,
        kind = c.Kind ?? CategoryKind.Daily,
        monthlyBudget = c.Budget,
        archived = c.Archived,
    };

    public static object Goal(WafraState s, WafraService core, Goal g, DateOnly today)
    {
        var p = core.GoalProgress(s, g.Id, today);
        return new
        {
            id = g.Id,
            name = g.Name,
            icon = g.Icon,
            target = p.Target,
            saved = p.Saved,
            remaining = p.Remaining,
            pct = p.Pct,
            deadline = g.Deadline,
            monthsLeft = p.MonthsLeft,
            monthlyNeeded = p.MonthlyNeeded,
            status = p.StatusKey,
            expectedByNow = p.ExpectedByNow,
            milestone = p.Milestone,
            autoMonthly = g.AutoMonthly,
            walletId = g.WalletId,
            wallet = WalletName(s, g.WalletId),
            archived = g.Archived,
        };
    }

    public static object Debt(WafraState s, Debt d, DateOnly today)
    {
        var outstanding = WafraService.DebtOutstanding(s, d.Id);
        var cur = WafraService.Cur(s);
        int? overdue = !d.Closed && d.DueDate is DateOnly due && due < today ? IsoDate.DaysBetween(due, today) : null;
        return new
        {
            id = d.Id,
            person = d.Person,
            direction = d.Direction,
            meaning = d.Direction == DebtDirection.Lent ? "owedToMe" : "iOwe",
            amount = d.Amount,
            paid = Money.FromMinor(Money.ToMinor(d.Amount, cur) - Money.ToMinor(outstanding, cur), cur),
            outstanding,
            date = d.Date,
            dueDate = d.DueDate,
            overdueDays = overdue,
            closed = d.Closed,
            walletId = d.WalletId,
            note = string.IsNullOrEmpty(d.Note) ? null : d.Note,
        };
    }

    public static object Recurring(WafraState s, Recurring r, string lang) => new
    {
        id = r.Id,
        kind = r.Kind,
        type = r.Type,
        amount = r.Amount,
        categoryId = r.CatId,
        category = r.CatId is null ? null : Name(s, r.CatId, lang),
        note = string.IsNullOrEmpty(r.Note) ? null : r.Note,
        freq = r.Freq,
        day = r.Day,
        dayMeaning = r.Freq == RecurrenceFreq.Monthly ? "day of month (clamped to month end)" : "weekday 0=Sunday..6=Saturday",
        anchor = r.Anchor,
        incomeSource = WafraService.IsIncomeSource(r),
        variable = r.Variable,
        variableMeaning = r.Variable ? "irregular income: amount = expected per month, never auto-posted; logged when received" : null,
        nextDate = r.NextDate,
        remainingCount = r.RemainingCount,
        active = r.Active,
        pausedReason = r.PausedReason,
        pausedReasonText = string.IsNullOrEmpty(r.PausedReason) ? null : Texts.PausedReason(r.PausedReason, lang),
        walletId = r.WalletId,
        wallet = WalletName(s, r.WalletId),
        member = r.MemberId is null ? null : MemberName(s, r.MemberId),
        goalId = r.GoalId,
        goal = r.GoalId is null ? null : WafraService.FindAny(s.Goals, r.GoalId)?.Name,
        loanId = r.LoanId,
    };

    public static object BudgetLine(WafraState s, CategorySpend c, string lang) => new
    {
        categoryId = c.CatId,
        category = Name(s, c.CatId, lang),
        spent = c.Spent,
        budget = c.Budget,
        left = c.Budget > 0 ? c.Budget - c.Spent : (decimal?)null,
        pct = c.Pct,
    };

    /// <summary>Compact month figures (MonthSummary with names).</summary>
    public static object Month(WafraState s, MonthSummary m, string lang) => new
    {
        month = m.From.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
        from = m.From,
        to = m.To,
        income = m.Income,
        expense = m.Expense,
        net = m.Net,
        savingsRatePct = m.Income > 0 ? Math.Round(m.Net / m.Income * 100, 1) : (decimal?)null,
        totalBudget = m.TotalBudget,
        budgetLeft = m.TotalBudget > 0 ? m.BudgetLeft : (decimal?)null,
        dailySpending = m.Daily.Spent,
        monthlyFixedSpending = m.Monthly.Spent,
        byCategory = m.ByCategory.Select(c => BudgetLine(s, c, lang)).ToList(),
        byMember = m.ByMember.Select(x => new { memberId = x.MemberId, member = MemberName(s, x.MemberId), spent = x.Spent }).ToList(),
    };
}
