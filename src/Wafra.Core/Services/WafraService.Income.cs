using System.Security.Cryptography;
using System.Text;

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

    /// <summary>W44: what the ledger holds for one schedule date (record id rec_&lt;rule&gt;_&lt;date&gt;, Tx or GoalTx).</summary>
    public enum OccurrenceState
    {
        /// <summary>No record: still needs a post (consumes RemainingCount).</summary>
        Missing,
        /// <summary>A live record exists (RecordDate = its actual date, e.g. an advance posting).</summary>
        PostedLive,
        /// <summary>Only a tombstone exists: never re-posted, and the money is not coming (not a payday, not reserved).</summary>
        PostedDeleted,
    }

    /// <summary>One upcoming schedule date of a rule. Posted = a record (live or deleted) exists; RecordDate = the live record's date.</summary>
    public readonly record struct ScheduledOccurrence(DateOnly Date, OccurrenceState State, DateOnly? RecordDate = null)
    {
        public bool Posted => State != OccurrenceState.Missing;
    }

    /// <summary>
    /// W27/W42: the shared finite-schedule iterator, with the same rules as CatchUpRecurring (W38). From NextDate (unposted backlog
    /// included) every schedule date in order; a date that already has a record (PostedLive / PostedDeleted) does NOT consume
    /// RemainingCount; each date that still needs a post consumes one, and the iteration ends when none are left (a finished rule
    /// yields nothing more). Inactive or deleted rules yield nothing.
    /// </summary>
    public static IEnumerable<ScheduledOccurrence> UpcomingOccurrences(WafraState s, Recurring r, int max = 400) =>
        UpcomingOccurrences(r, RecordIds(s), max);

    private static IEnumerable<ScheduledOccurrence> UpcomingOccurrences(Recurring r, Dictionary<string, (bool Live, DateOnly Date)> records, int max = 400)
    {
        if (r.Deleted || !r.Active || r.NextDate == default) yield break;
        var remaining = r.RemainingCount;
        var d = r.NextDate;
        for (var i = 0; i < max; i++, d = NextOccurrence(r.Freq, r.Day, d))
        {
            if (records.TryGetValue(OccurrenceId(r.Id, d), out var rec))
            {
                yield return rec.Live ? new(d, OccurrenceState.PostedLive, rec.Date) : new(d, OccurrenceState.PostedDeleted);
                continue;
            }
            if (remaining is int rc) { if (rc <= 0) yield break; remaining = rc - 1; }
            yield return new(d, OccurrenceState.Missing);
        }
    }

    /// <summary>Occurrences that still need a post (UpcomingOccurrences without the already-posted ones).</summary>
    public static IEnumerable<DateOnly> PendingOccurrences(WafraState s, Recurring r, int max = 400) =>
        UpcomingOccurrences(s, r, max).Where(o => !o.Posted).Select(o => o.Date);

    /// <summary>Every Tx and GoalTx id (live or deleted) → (live, date); a live record wins over a tombstone with the same id.</summary>
    private static Dictionary<string, (bool Live, DateOnly Date)> RecordIds(WafraState s)
    {
        var ids = new Dictionary<string, (bool Live, DateOnly Date)>(StringComparer.Ordinal);
        void Put(string id, bool deleted, DateOnly date)
        {
            if (!ids.TryGetValue(id, out var cur) || (!cur.Live && !deleted)) ids[id] = (!deleted, date);
        }
        foreach (var t in s.Tx) Put(t.Id, t.Deleted, t.Date);
        foreach (var g in s.GoalTx) Put(g.Id, g.Deleted, g.Date);
        return ids;
    }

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

    /// <summary>The id of a rule's occurrence record: rec_&lt;ruleId&gt;_&lt;yyyy-MM-dd&gt; (auto-posts and variable check-ins alike).</summary>
    public static string OccurrenceId(string ruleId, DateOnly occurrence) => "rec_" + ruleId + "_" + occurrence.ToIso();

    /// <summary>Deep link of a variable-income check-in: wafra://income/&lt;ruleId&gt;?occurrence=yyyy-MM-dd (briefing + notification).</summary>
    public static string IncomeCheckLink(string ruleId, DateOnly occurrence) => "wafra://income/" + ruleId + "?occurrence=" + occurrence.ToIso();

    /// <summary>W32: true when a live income tx linked to the rule confirms the occurrence: id OccurrenceId(rule, occurrence) or
    /// Tx.Occurrence == occurrence (legacy check-ins, see MigrateLegacyCheckIns). Its Date (the day the money arrived) can be any day.</summary>
    public static bool VariableIncomeReceived(WafraState s, Recurring r, DateOnly occurrence)
    {
        if (Find(s.Tx, OccurrenceId(r.Id, occurrence)) is { } t && t.RecurringId == r.Id) return true;
        return Live(s.Tx).Any(x => x.RecurringId == r.Id && x.Type == TxType.Income && x.Occurrence == occurrence);
    }

    /// <summary>
    /// Migrate step: check-ins logged before occurrence ids (income tx linked to a variable rule, id not rec_&lt;rule&gt;_&lt;date&gt;,
    /// no Occurrence) get Tx.Occurrence = the occurrence their date belonged to: monthly → the occurrence in tx.Date's month;
    /// weekly/biweekly → the nearest occurrence (a tie → the earlier one); never before StartsOn. Deterministic and only fills
    /// nulls, so it does not Touch (every device derives the same value; ids and versions stay unchanged).
    /// </summary>
    internal static void MigrateLegacyCheckIns(WafraState s)
    {
        var rules = s.Recurring.Where(r => r is { Variable: true } && IsIncomeSource(r)).ToDictionary(r => r.Id, StringComparer.Ordinal);
        if (rules.Count == 0) return;
        foreach (var t in s.Tx)
        {
            if (t is null || t.Occurrence is not null || t.Type != TxType.Income || t.RecurringId is null) continue;
            if (!rules.TryGetValue(t.RecurringId, out var r) || t.Id.StartsWith("rec_" + r.Id + "_", StringComparison.Ordinal)) continue;
            t.Occurrence = LegacyOccurrence(r, t.Date);
        }
    }

    /// <summary>
    /// W40: at most one live confirmation per (variable rule, occurrence). Merge matches by id, so a legacy check-in (random id,
    /// Tx.Occurrence) and a canonical one (OccurrenceId) for the same occurrence from two offline devices would both survive. For every
    /// (RecurringId, occurrence) group with more than one live income tx that includes the canonical id: the canonical tx is kept,
    /// carrying the receipt (amount/date/wallet/member/note) of the newest member by CompareVersion; every other member is tombstoned.
    /// W43: changed records get a version derived only from the group, never the wall clock: UpdatedAt = max(UpdatedAt of the group)
    /// + 1 tick, and (W45) DeviceId = ReconcileDeviceIdFor(newest) = "reconcile:" + a hash of the winning receipt's id and full
    /// version. It beats every participating record (so it propagates); identical inputs give identical records on every device (so
    /// re-importing the same backup is a no-op and cannot out-date a later local edit); and two devices that resolved DIFFERENT
    /// winners at the same tick get different DeviceIds, so LWW orders them and both converge. Runs on the merged result (after the
    /// LWW comparison) and when a ledger is loaded, never on an incoming payload. Groups without a canonical tx (two check-ins logged
    /// by an old build, possibly genuine partial receipts) are left alone. Returns the number of groups resolved.
    /// </summary>
    internal static int ReconcileVariableConfirmations(WafraState s)
    {
        var rules = s.Recurring.Where(r => r is { Variable: true } && IsIncomeSource(r)).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        if (rules.Count == 0) return 0;
        var groups = Live(s.Tx)
            .Where(t => t.Type == TxType.Income && t.RecurringId is not null && rules.Contains(t.RecurringId))
            .Select(t => (Tx: t, Occ: ConfirmedOccurrence(t)))
            .Where(x => x.Occ is not null)
            .GroupBy(x => (Rule: x.Tx.RecurringId!, Occ: x.Occ!.Value))
            .Where(g => g.Count() > 1)
            .ToList();
        var resolved = 0;
        foreach (var g in groups)
        {
            var items = g.Select(x => x.Tx).ToList();
            var keep = items.FirstOrDefault(t => t.Id == OccurrenceId(g.Key.Rule, g.Key.Occ));
            if (keep is null) continue;
            var newest = items.Aggregate((a, b) => CompareVersion(a, b) >= 0 ? a : b);
            var version = items.Max(t => t.UpdatedAt).ToUniversalTime().AddTicks(1);
            var device = ReconcileDeviceIdFor(newest);
            if (!ReferenceEquals(newest, keep))
            {
                keep.Amount = newest.Amount; keep.Date = newest.Date; keep.WalletId = newest.WalletId; keep.MemberId = newest.MemberId;
                keep.Note = newest.Note; keep.Occurrence = g.Key.Occ;
                Stamp(keep, version, device);
            }
            foreach (var t in items.Where(t => !ReferenceEquals(t, keep))) { t.Deleted = true; Stamp(t, version, device); }
            resolved++;
        }
        return resolved;
    }

    /// <summary>The occurrence a variable-income tx confirms: Tx.Occurrence, else the date in a canonical rec_&lt;rule&gt;_&lt;date&gt; id.</summary>
    private static DateOnly? ConfirmedOccurrence(Tx t)
    {
        if (t.Occurrence is DateOnly o) return o;
        var prefix = "rec_" + t.RecurringId + "_";
        return t.Id.StartsWith(prefix, StringComparison.Ordinal) && IsoDate.TryParse(t.Id[prefix.Length..], out var d) ? d : null;
    }

    /// <summary>Prefix of the DeviceId stamped by ReconcileVariableConfirmations.</summary>
    public const string ReconcileDevicePrefix = "reconcile:";

    /// <summary>W45: the deterministic DeviceId of a reconciliation whose winning receipt is <paramref name="winner"/>:
    /// "reconcile:" + the first 16 hex chars of SHA-256(winner.Id | winner.UpdatedAt UTC ticks | winner.DeviceId).</summary>
    public static string ReconcileDeviceIdFor(SyncEntity winner)
    {
        var key = winner.Id + "|" + winner.UpdatedAt.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + (winner.DeviceId ?? "");
        return ReconcileDevicePrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
    }

    private static void Stamp(SyncEntity e, DateTimeOffset version, string deviceId)
    {
        e.UpdatedAt = version;
        e.DeviceId = deviceId;
    }

    private static DateOnly LegacyOccurrence(Recurring r, DateOnly date)
    {
        DateOnly occ;
        if (r.Freq == RecurrenceFreq.Monthly) occ = OccurrenceInMonth(date.Year, date.Month, r.Day);
        else
        {
            var next = FirstOccurrence(r.Freq, r.Day, date, r.Anchor);
            var prev = next.AddDays(r.Freq == RecurrenceFreq.Biweekly ? -14 : -7);
            occ = next == date || IsoDate.DaysBetween(prev, date) > IsoDate.DaysBetween(date, next) ? next : prev;
        }
        return r.StartsOn is DateOnly so && occ < so ? FirstOccurrence(r.Freq, r.Day, so, r.Anchor) : occ;
    }

    /// <summary>True when the date is an occurrence of the rule's schedule (and not before its StartsOn).</summary>
    public static bool IsOccurrence(Recurring r, DateOnly d) =>
        (r.StartsOn is not DateOnly so || d >= so) && FirstOccurrence(r.Freq, r.Day, d, r.Anchor) == d;

    /// <summary>Active variable sources whose latest occurrence (≤ today) has not been confirmed yet → (rule, occurrence).</summary>
    public static List<(Recurring Rule, DateOnly Occurrence)> VariableIncomeDue(WafraState s, DateOnly today)
    {
        var due = new List<(Recurring, DateOnly)>();
        foreach (var r in IncomeSources(s).Where(r => r.Active && r.Variable))
            if (LatestOccurrence(r, today) is DateOnly d && !VariableIncomeReceived(s, r, d)) due.Add((r, d));
        return due;
    }

    private static DateOnly? LatestOccurrence(Recurring r, DateOnly day)
    {
        var from = r.StartsOn is DateOnly so && so > day.AddDays(-35) ? so : day.AddDays(-35);
        return Occurrences(r, from, day).Select(d => (DateOnly?)d).LastOrDefault();
    }

    /// <summary>
    /// The occurrence a check-in made on <paramref name="day"/> without naming one confirms: the latest occurrence ≤ day when it is
    /// unconfirmed (a late check-in), else the next one (early receipt); before the first occurrence, the first one.
    /// </summary>
    public static DateOnly CurrentVariableOccurrence(WafraState s, Recurring r, DateOnly day)
    {
        var latest = LatestOccurrence(r, day);
        if (latest is DateOnly l)
        {
            return VariableIncomeReceived(s, r, l) ? NextOccurrence(r.Freq, r.Day, l) : l;
        }
        var start = r.StartsOn is DateOnly so && so > day ? so : day;
        return FirstOccurrence(r.Freq, r.Day, start, r.Anchor);
    }

    /// <summary>Legacy one-tap "I received it" (receipt date = date ?? today): confirms CurrentVariableOccurrence(date ?? today).</summary>
    public Tx LogVariableIncome(WafraState s, string recurringId, decimal amount, DateOnly? date = null, string? walletId = null, string? note = null)
    {
        var r = Find(s.Recurring, recurringId) ?? throw Fail(ErrorCodes.NotFound);
        if (!IsIncomeSource(r) || !r.Variable) throw Fail(ErrorCodes.Recurring);
        var day = date ?? Today;
        return LogVariableIncome(s, recurringId, CurrentVariableOccurrence(s, r, day), amount, day, walletId, note);
    }

    /// <summary>
    /// W32: confirms one occurrence of a variable source with the actual amount. The income tx has the deterministic id
    /// OccurrenceId(rule, occurrence) (RecurringId = rule, Source manual, Date = receivedDate ?? today: any day). Idempotent:
    /// confirming the same occurrence again updates that tx (or is a no-op when nothing changed; a deleted one is restored), never a
    /// second tx. occurrence must be on the rule's schedule (not before StartsOn) → else err_date.
    /// </summary>
    public Tx LogVariableIncome(WafraState s, string recurringId, DateOnly occurrence, decimal amount, DateOnly? receivedDate = null,
        string? walletId = null, string? note = null)
    {
        var r = Find(s.Recurring, recurringId) ?? throw Fail(ErrorCodes.NotFound);
        if (!IsIncomeSource(r) || !r.Variable) throw Fail(ErrorCodes.Recurring);
        if (!IsOccurrence(r, occurrence)) throw Fail(ErrorCodes.Date);
        var id = OccurrenceId(r.Id, occurrence);
        var wallet = walletId ?? (GetWallet(s, r.WalletId) is not null ? r.WalletId : null);
        var member = Find(s.Settings.Members, r.MemberId) is not null ? r.MemberId : null;
        var date = receivedDate ?? Today;
        var old = FindAny(s.Tx, id);
        if (old is null)
            return AddTx(s, new TxInput
            {
                Id = id, Type = TxType.Income, Amount = amount, CatId = r.CatId, WalletId = wallet, MemberId = member, Note = note ?? r.Note,
                Date = date, RecurringId = r.Id, Source = TxSources.Manual, Occurrence = occurrence,
            })!;
        if (old.RecurringId != r.Id) throw Fail(ErrorCodes.Recurring);
        var a = Amount(s, amount);
        var w = walletId is null && !old.Deleted && GetWallet(s, old.WalletId) is not null ? old.WalletId : WalletOrDefault(s, wallet);
        var n = note is null && !old.Deleted ? old.Note : CleanText(note ?? r.Note);
        if (!old.Deleted && old.Amount == a && old.WalletId == w && old.Date == date && old.Note == n && old.Occurrence == occurrence) return old; // no-op
        old.Deleted = false; old.Type = TxType.Income; old.Amount = a; old.WalletId = w; old.Date = date; old.Note = n;
        old.CatId = r.CatId; old.Source = TxSources.Manual; old.Occurrence = occurrence;
        Touch(s, old);
        return old;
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
        var recordIds = RecordIds(state);
        // W44: payday = min over two independent sets, across every fixed income source:
        //  (1) per rule, the first occurrence after today that still needs a post (Missing; posted/deleted ones are skipped, and
        //      backlog occurrences consume the remaining count, W27). Later Missing dates of the same rule are later still.
        //  (2) EVERY live receipt already recorded for such a rule (occurrence id rec_<rule>_<date>) whose own date is after today:
        //      an advance posting of any occurrence (even a later one) can arrive first. A receipt dated today or earlier is already
        //      in the balance; a deleted one (tombstone) never arrives.
        var fixedIncome = IncomeSources(state).Where(r => !r.Variable).ToList();
        foreach (var r in fixedIncome)
            foreach (var n in UpcomingOccurrences(r, recordIds))
                if (n.State == OccurrenceState.Missing && n.Date > date)
                {
                    if (next is null || n.Date < next) next = n.Date;
                    break;
                }
        var fixedIds = fixedIncome.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var t in Live(state.Tx))
            if (t.Type == TxType.Income && t.Date > date && t.RecurringId is string rid && fixedIds.Contains(rid)
                && t.Id.StartsWith("rec_" + rid + "_", StringComparison.Ordinal) && (next is null || t.Date < next))
                next = t.Date;
        if (next is not DateOnly payday) return new SafeToSpendInfo(month, "month", null, 0, 0, 0, 0);

        var days = Math.Max(1, IsoDate.DaysBetween(date, payday));
        long spendable = 0, bills = 0, goals = 0;
        var spendWallets = ActiveWallets(state).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in spendWallets) spendable += Money.ToMinor(WalletBalance(state, id, date), c);
        // W42: (1) records that already exist but are dated after today (not in the balance yet), once each, at their own amount
        foreach (var t in Live(state.Tx))
            if (t.Type == TxType.Expense && t.Date > date && t.Date < payday && t.WalletId is not null && spendWallets.Contains(t.WalletId))
                bills += Money.ToMinor(t.Amount, c);
        foreach (var g in Live(state.GoalTx))
            if (g.Amount > 0 && g.Date > date && g.Date < payday && g.WalletId is not null && spendWallets.Contains(g.WalletId))
                goals += Money.ToMinor(g.Amount, c);
        // (2) occurrences that still need a post before payday; RemainingCount applies only to these
        foreach (var r in ActiveRecurring(state))
        {
            if (r.Variable || r.NextDate == default) continue;
            var isBill = r.Kind == RecurringKind.Tx && r.Type == TxType.Expense;
            if (!isBill && r.Kind != RecurringKind.Goal) continue;
            var due = UpcomingOccurrences(r, recordIds).TakeWhile(o => o.Date < payday).Count(o => !o.Posted);
            var sum = Money.ToMinor(r.Amount, c) * due;
            if (isBill) bills += sum; else goals += sum;
        }
        var pool = spendable - bills - goals;
        var cash = pool <= 0 ? 0m : Money.FromMinor(pool / days, c);
        var hasBudget = Live(state.Categories).Any(x => x.Type == TxType.Expense && !x.Archived && x.Budget > 0);
        var (amount, basis) = hasBudget && month < cash ? (month, "budget") : (cash, "cashflow");
        return new SafeToSpendInfo(amount, basis, payday, days, Money.FromMinor(spendable, c), Money.FromMinor(bills, c), Money.FromMinor(goals, c));
    }
}
