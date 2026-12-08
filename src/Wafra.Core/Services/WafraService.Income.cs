namespace Wafra.Core;

/// <summary>
/// Safe-to-spend breakdown. Basis: "cashflow" (spendable balance until the next fixed income), "budget" (the monthly budget
/// was lower) or "month" (no fixed income source: the month formula). NextIncome/Days are set for cashflow/budget.
/// </summary>
public sealed record SafeToSpendInfo(decimal Amount, string Basis, DateOnly? NextIncome, int Days, decimal Spendable,
    decimal UpcomingBills, decimal UpcomingGoals);

public sealed partial class WafraService
{
    // ================================================================ schedule helpers
    private static DateOnly PrevOccurrence(Recurring r, DateOnly d) => r.Freq switch
    {
        RecurrenceFreq.Weekly => d.AddDays(-7),
        RecurrenceFreq.Biweekly => d.AddDays(-14),
        _ => OccurrenceInMonth(d.AddMonths(-1).Year, d.AddMonths(-1).Month, r.Day),
    };

    /// <summary>Schedule dates of a rule in [from, to] (from its Day/Anchor, independent of NextDate).</summary>
    public static IEnumerable<DateOnly> Occurrences(Recurring r, DateOnly from, DateOnly to)
    {
        if (to < from) yield break;
        if (r.Freq == RecurrenceFreq.Monthly)
        {
            for (var m = new DateOnly(from.Year, from.Month, 1); m <= to; m = m.AddMonths(1))
            {
                var d = OccurrenceInMonth(m.Year, m.Month, r.Day);
                if (d >= from && d <= to) yield return d;
            }
            yield break;
        }
        var step = r.Freq == RecurrenceFreq.Biweekly ? 14 : 7;
        for (var d = FirstOccurrence(r.Freq, r.Day, from, r.Anchor); d <= to; d = d.AddDays(step)) yield return d;
    }

    /// <summary>
    /// W27: the shared finite-schedule iterator. Every occurrence still to be posted, from NextDate (unposted backlog included),
    /// respecting RemainingCount (a finished rule yields nothing). Inactive or deleted rules yield nothing.
    /// </summary>
    public static IEnumerable<DateOnly> PendingOccurrences(Recurring r, int max = 400)
    {
        if (r.Deleted || !r.Active || r.NextDate == default) yield break;
        var d = r.NextDate;
        for (var i = 0; (r.RemainingCount is null || i < r.RemainingCount) && i < max; i++, d = NextOccurrence(r.Freq, r.Day, d))
            yield return d;
    }

    /// <summary>Pending occurrences strictly before end.</summary>
    private static IEnumerable<DateOnly> DueBefore(Recurring r, DateOnly end) => PendingOccurrences(r).TakeWhile(d => d < end);

    // ================================================================ income sources
    /// <summary>Live income rules (Recurring with Kind Tx, Type Income).</summary>
    public static IEnumerable<Recurring> IncomeSources(WafraState s) => Live(s.Recurring).Where(IsIncomeSource);

    private static string SourceName(WafraState s, Recurring r) =>
        string.IsNullOrEmpty(r.Note) ? CategoryName(s, r.CatId) : r.Note!;

    /// <summary>
    /// Income per source for the month of <paramref name="month"/>: one row per income rule (active, or with income received this
    /// month) — Expected = Amount × occurrences in the month (fixed) or Amount (variable), Received = its linked transactions —
    /// then unlinked income transactions grouped by (CatId, MemberId) with Expected 0. Rules first (Expected desc), then the rest.
    /// </summary>
    public static List<IncomeSourceRow> IncomeBySource(WafraState s, DateOnly month)
    {
        var (from, to) = IsoDate.MonthRange(month);
        var c = Cur(s);
        var received = new Dictionary<string, long>(StringComparer.Ordinal);
        var unlinked = new Dictionary<(string?, string?), long>();
        var unlinkedOrder = new List<(string?, string?)>();
        var rules = IncomeSources(s).ToDictionary(r => r.Id, StringComparer.Ordinal);
        foreach (var t in Live(s.Tx))
        {
            if (t.Type != TxType.Income || t.Date < from || t.Date > to) continue;
            var a = Money.ToMinor(t.Amount, c);
            if (t.RecurringId is not null && rules.ContainsKey(t.RecurringId)) { received[t.RecurringId] = received.GetValueOrDefault(t.RecurringId) + a; continue; }
            var key = (t.CatId, t.MemberId);
            if (!unlinked.ContainsKey(key)) { unlinked[key] = 0; unlinkedOrder.Add(key); }
            unlinked[key] += a;
        }
        var rows = new List<(IncomeSourceRow Row, long Exp)>();
        foreach (var r in rules.Values)
        {
            var got = received.GetValueOrDefault(r.Id);
            if (!r.Active && got == 0) continue;
            var start = r.StartsOn is DateOnly so && so > from ? so : from;
            var occ = Occurrences(r, start, to).Count();
            long exp = !r.Active || occ == 0 ? 0 : r.Variable ? Money.ToMinor(r.Amount, c) : Money.ToMinor(r.Amount, c) * occ;
            rows.Add((new IncomeSourceRow(r.Id, SourceName(s, r), r.CatId, r.MemberId, r.Freq, r.Variable, Money.FromMinor(exp, c),
                Money.FromMinor(got, c), occ) { StartsOn = r.StartsOn is DateOnly st && st > from ? st : null }, exp));
        }
        var result = rows.OrderByDescending(x => x.Exp).ThenBy(x => x.Row.RecurringId, StringComparer.Ordinal).Select(x => x.Row).ToList();
        result.AddRange(unlinkedOrder.OrderByDescending(k => unlinked[k]).ThenBy(k => k.Item1, StringComparer.Ordinal)
            .Select(k => new IncomeSourceRow(null, CategoryName(s, k.Item1), k.Item1, k.Item2, null, false, 0m, Money.FromMinor(unlinked[k], c), 0)));
        return result;
    }

    /// <summary>Expected income of the month from active sources: fixed = Amount × occurrences in the month, variable = Amount.</summary>
    public static decimal ExpectedMonthlyIncome(WafraState s, DateOnly month)
    {
        var c = Cur(s);
        return Money.FromMinor(IncomeBySource(s, month).Where(r => r.RecurringId is not null).Sum(r => Money.ToMinor(r.Expected, c)), c);
    }

    /// <summary>Days before a weekly/biweekly variable occurrence from which a receipt counts for it.</summary>
    public const int VariableIncomeLeadDays = 3;

    /// <summary>
    /// W26: the (inclusive) period a variable occurrence owns. Periods never overlap, so one receipt clears exactly one check-in:
    /// monthly → its calendar month; weekly/biweekly → [occurrence − 3 days, next occurrence − 3 days).
    /// </summary>
    public static (DateOnly From, DateOnly To) VariablePeriod(Recurring r, DateOnly occurrence) =>
        r.Freq == RecurrenceFreq.Monthly ? IsoDate.MonthRange(occurrence)
            : (occurrence.AddDays(-VariableIncomeLeadDays), NextOccurrence(r.Freq, r.Day, occurrence).AddDays(-VariableIncomeLeadDays - 1));

    /// <summary>True when an income transaction linked to the rule falls in the occurrence's period.</summary>
    public static bool VariableIncomeReceived(WafraState s, Recurring r, DateOnly occurrence)
    {
        var (f, t) = VariablePeriod(r, occurrence);
        return Live(s.Tx).Any(x => x.Type == TxType.Income && x.RecurringId == r.Id && x.Date >= f && x.Date <= t);
    }

    /// <summary>Active variable sources whose latest occurrence (≤ today) has not been received yet → (rule, occurrence).</summary>
    public static List<(Recurring Rule, DateOnly Occurrence)> VariableIncomeDue(WafraState s, DateOnly today)
    {
        var due = new List<(Recurring, DateOnly)>();
        foreach (var r in IncomeSources(s).Where(r => r.Active && r.Variable))
        {
            var from = r.StartsOn is DateOnly so && so > today.AddDays(-35) ? so : today.AddDays(-35);
            var last = Occurrences(r, from, today).Select(d => (DateOnly?)d).LastOrDefault();
            if (last is DateOnly d && !VariableIncomeReceived(s, r, d)) due.Add((r, d));
        }
        return due;
    }

    /// <summary>One-tap "I received it": logs the actual amount of a variable source as income (linked by RecurringId, Source manual).</summary>
    public Tx LogVariableIncome(WafraState s, string recurringId, decimal amount, DateOnly? date = null, string? walletId = null, string? note = null)
    {
        var r = Find(s.Recurring, recurringId) ?? throw Fail(ErrorCodes.NotFound);
        if (!IsIncomeSource(r) || !r.Variable) throw Fail(ErrorCodes.Recurring);
        return AddTx(s, new TxInput
        {
            Type = TxType.Income, Amount = amount, CatId = r.CatId, WalletId = walletId ?? (GetWallet(s, r.WalletId) is not null ? r.WalletId : null),
            MemberId = Find(s.Settings.Members, r.MemberId) is not null ? r.MemberId : null, Note = note ?? r.Note, Date = date ?? Today,
            RecurringId = r.Id, Source = TxSources.Manual,
        })!;
    }

    // ================================================================ safe to spend
    /// <summary>
    /// Safe to spend today.
    /// <para>With a fixed (non-variable) active income source: cashflow = (spendable balance − fixed bills due before the next
    /// income − goal deposits due before it) / days until the next income (today counted, payday excluded). Spendable balance =
    /// live, non-archived wallets as of today (goal money is already outside wallet balances). Edge rule: a bill or goal deposit
    /// due ON the payday is NOT subtracted (it is paid from that income); an unposted backlog (due before today) is. When
    /// expense budgets are set, the result is min(cashflow, budget formula) so a budget is never overridden.</para>
    /// <para>Without a fixed income source: the month formula (budget pool, else income − expense, over the days left in the month).</para>
    /// Never negative; floored to the minor unit.
    /// </summary>
    public static SafeToSpendInfo SafeToSpend(WafraState state, DateOnly date)
    {
        var c = Cur(state);
        var month = MonthSafeToSpend(state, date);
        DateOnly? next = null;
        foreach (var r in IncomeSources(state).Where(r => !r.Variable))
        {
            // the first still-pending occurrence after today; backlog occurrences consume the remaining count (W27)
            foreach (var n in PendingOccurrences(r))
            {
                if (n <= date) continue;
                if (next is null || n < next) next = n;
                break;
            }
        }
        if (next is not DateOnly payday) return new SafeToSpendInfo(month, "month", null, 0, 0, 0, 0);

        var days = Math.Max(1, IsoDate.DaysBetween(date, payday));
        long spendable = 0, bills = 0, goals = 0;
        foreach (var w in ActiveWallets(state)) spendable += Money.ToMinor(WalletBalance(state, w.Id, date), c);
        foreach (var r in ActiveRecurring(state))
        {
            if (r.Variable || r.NextDate == default) continue;
            var isBill = r.Kind == RecurringKind.Tx && r.Type == TxType.Expense;
            if (!isBill && r.Kind != RecurringKind.Goal) continue;
            var sum = Money.ToMinor(r.Amount, c) * DueBefore(r, payday).Count();
            if (isBill) bills += sum; else goals += sum;
        }
        var pool = spendable - bills - goals;
        var cash = pool <= 0 ? 0m : Money.FromMinor(pool / days, c);
        var hasBudget = Live(state.Categories).Any(x => x.Type == TxType.Expense && !x.Archived && x.Budget > 0);
        var (amount, basis) = hasBudget && month < cash ? (month, "budget") : (cash, "cashflow");
        return new SafeToSpendInfo(amount, basis, payday, days, Money.FromMinor(spendable, c), Money.FromMinor(bills, c), Money.FromMinor(goals, c));
    }
}
