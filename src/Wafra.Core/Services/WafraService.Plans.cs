namespace Wafra.Core;

public sealed partial class WafraService
{
    // ================================================================ recurring
    private static DateOnly OccurrenceInMonth(int y, int m, int day) => new(y, m, Math.Min(day, DateTime.DaysInMonth(y, m)));

    /// <summary>First occurrence ≥ from. Monthly keeps the anchor day and clamps to month end.</summary>
    public static DateOnly FirstOccurrence(RecurrenceFreq freq, int day, DateOnly from) => FirstOccurrence(freq, day, from, null);

    /// <summary>First occurrence ≥ from. Biweekly: Anchor ± 14·k (no anchor → the first Day-weekday ≥ from).</summary>
    public static DateOnly FirstOccurrence(RecurrenceFreq freq, int day, DateOnly from, DateOnly? anchor)
    {
        if (freq == RecurrenceFreq.Biweekly)
        {
            var a = anchor ?? FirstOccurrence(RecurrenceFreq.Weekly, day, from);
            var diff = IsoDate.DaysBetween(a, from);
            return diff <= 0 ? a.AddDays(diff / 14 * 14) : a.AddDays((diff + 13) / 14 * 14);
        }
        if (freq == RecurrenceFreq.Weekly) return from.AddDays(((day - IsoDate.DayOfWeek(from)) % 7 + 7) % 7);
        var cand = OccurrenceInMonth(from.Year, from.Month, day);
        if (cand >= from) return cand;
        var n = new DateOnly(from.Year, from.Month, 1).AddMonths(1);
        return OccurrenceInMonth(n.Year, n.Month, day);
    }

    public static DateOnly NextOccurrence(RecurrenceFreq freq, int day, DateOnly date)
    {
        if (freq == RecurrenceFreq.Weekly) return date.AddDays(7);
        if (freq == RecurrenceFreq.Biweekly) return date.AddDays(14);
        var n = new DateOnly(date.Year, date.Month, 1).AddMonths(1);
        return OccurrenceInMonth(n.Year, n.Month, day);
    }

    private static void CheckRecurringShape(RecurrenceFreq? freq, int day)
    {
        if (freq is not (RecurrenceFreq.Monthly or RecurrenceFreq.Weekly or RecurrenceFreq.Biweekly)) throw Fail(ErrorCodes.Recurring);
        if (freq == RecurrenceFreq.Monthly && (day < 1 || day > 31)) throw Fail(ErrorCodes.Recurring);
        if (freq != RecurrenceFreq.Monthly && (day < 0 || day > 6)) throw Fail(ErrorCodes.Recurring);
    }

    private static int? CheckCount(int? n)
    {
        if (n is < 0) throw Fail(ErrorCodes.Recurring);
        return n;
    }

    public static IEnumerable<Recurring> ActiveRecurring(WafraState state) => Live(state.Recurring).Where(r => r.Active);

    /// <summary>Income sources never count toward Limits.FreeRecurring (the free quota is for bills/expenses and goal deposits).</summary>
    public static bool IsIncomeSource(Recurring r) => r.Kind == RecurringKind.Tx && r.Type == TxType.Income;

    /// <summary>Active rules that count toward Limits.FreeRecurring (everything except income sources).</summary>
    public static int LimitedRecurringCount(WafraState state) => ActiveRecurring(state).Count(r => !IsIncomeSource(r));

    private void RecurringLimitCheck(WafraState state)
    {
        if (LimitedRecurringCount(state) >= Limits.FreeRecurring && !HasPro(state)) throw Fail(ErrorCodes.ProRequired);
    }

    /// <summary>
    /// Day defaults to StartDate's day (monthly) or weekday (weekly). NextDate = first occurrence ≥ StartDate (default today).
    /// Free: Limits.FreeRecurring active rules.
    /// </summary>
    public Recurring AddRecurring(WafraState state, RecurringInput input, DateOnly? today = null) =>
        AddRecurringCore(state, input, today, skipLimit: false);

    private Recurring AddRecurringCore(WafraState state, RecurringInput input, DateOnly? today, bool skipLimit)
    {
        var kind = input.Kind == RecurringKind.Goal ? RecurringKind.Goal : RecurringKind.Tx;
        var income = kind == RecurringKind.Tx && input.Type == TxType.Income;
        if (!skipLimit && !income) RecurringLimitCheck(state);
        if (input.Variable && !income) throw Fail(ErrorCodes.Recurring);
        var start = input.StartDate ?? today ?? Today;
        var day = input.Freq == RecurrenceFreq.Biweekly && input.Anchor is DateOnly an && input.Day is null ? IsoDate.DayOfWeek(an)
            : input.Day ?? (input.Freq is RecurrenceFreq.Weekly or RecurrenceFreq.Biweekly ? IsoDate.DayOfWeek(start) : start.Day);
        CheckRecurringShape(input.Freq, day);
        var anchor = input.Freq == RecurrenceFreq.Biweekly ? input.Anchor ?? FirstOccurrence(RecurrenceFreq.Weekly, day, start)
            : input.Freq == RecurrenceFreq.Weekly ? input.Anchor : null;
        if (anchor is DateOnly ad && IsoDate.DayOfWeek(ad) != day) throw Fail(ErrorCodes.Recurring);
        var r = new Recurring
        {
            Id = string.IsNullOrEmpty(input.Id) ? Uid() : input.Id, Kind = kind, Amount = Amount(state, input.Amount),
            Note = CleanText(input.Note), Freq = input.Freq!.Value, Day = day, WalletId = WalletOrDefault(state, input.WalletId),
            NextDate = FirstOccurrence(input.Freq!.Value, day, start, anchor), RemainingCount = CheckCount(input.RemainingCount), Active = true,
            Anchor = anchor, Variable = input.Variable,
        };
        r.StartsOn = r.NextDate;
        if (kind == RecurringKind.Goal)
        {
            var g = Find(state.Goals, input.GoalId) ?? throw Fail(ErrorCodes.Goal);
            r.Type = null; r.CatId = null; r.GoalId = g.Id;
        }
        else
        {
            CheckTypeCat(state, input.Type, input.CatId);
            r.Type = input.Type; r.CatId = input.CatId;
            r.MemberId = MemberOrDefault(state, input.MemberId);
        }
        if (!string.IsNullOrEmpty(input.LoanId)) r.LoanId = input.LoanId;
        if (r.RemainingCount == 0) r.Active = false;
        return AddRecord(state, state.Recurring, r);
    }

    /// <summary>Only future occurrences change. A schedule change or re-activation recomputes NextDate from today.</summary>
    public Recurring UpdateRecurring(WafraState state, string id, RecurringPatch patch, DateOnly? today = null)
    {
        var r = Find(state.Recurring, id) ?? throw Fail(ErrorCodes.NotFound);
        if (patch.Active == true && !r.Active && !IsIncomeSource(r)) RecurringLimitCheck(state);
        var amount = patch.Amount is decimal a ? Amount(state, a) : r.Amount;
        var note = patch.Note is not null ? CleanText(patch.Note) : r.Note;
        var freq = patch.Freq ?? r.Freq;
        var day = patch.Day ?? r.Day;
        var active = patch.Active ?? r.Active;
        var walletId = patch.WalletId is not null ? WalletOrDefault(state, patch.WalletId) : r.WalletId;
        var remaining = patch.RemainingCount.IsSet ? CheckCount(patch.RemainingCount.Value) : r.RemainingCount;
        TxType? type = r.Type; string? catId = r.CatId, memberId = r.MemberId;
        if (r.Kind != RecurringKind.Goal)
        {
            type = patch.Type ?? r.Type;
            catId = patch.CatId ?? r.CatId;
            memberId = patch.MemberId is not null ? MemberOrDefault(state, patch.MemberId) : r.MemberId;
            CheckTypeCat(state, type, catId);
        }
        CheckRecurringShape(freq, day);
        var variable = patch.Variable ?? r.Variable;
        if (variable && !(r.Kind == RecurringKind.Tx && type == TxType.Income)) throw Fail(ErrorCodes.Recurring);
        if (IsIncomeSource(r) && type == TxType.Expense && active && !HasPro(state) && LimitedRecurringCount(state) >= Limits.FreeRecurring)
            throw Fail(ErrorCodes.ProRequired);
        DateOnly? anchor = freq == RecurrenceFreq.Monthly ? null : patch.Anchor ?? (freq == r.Freq && day == r.Day ? r.Anchor : null);
        if (freq == RecurrenceFreq.Biweekly) anchor ??= FirstOccurrence(RecurrenceFreq.Weekly, day, today ?? Today);
        if (anchor is DateOnly ad && IsoDate.DayOfWeek(ad) != day) throw Fail(ErrorCodes.Recurring);
        // Re-activating a rule paused by a posting failure (W07) keeps NextDate, so the missed occurrence is caught up.
        var resumingPaused = active && !r.Active && r.PausedReason is not null;
        var reschedule = freq != r.Freq || day != r.Day || anchor != r.Anchor || (active && !r.Active && !resumingPaused);
        r.Amount = amount; r.Note = note; r.Freq = freq; r.Day = day; r.Active = active; r.WalletId = walletId;
        r.RemainingCount = remaining; r.Type = type; r.CatId = catId; r.MemberId = memberId; r.Anchor = anchor; r.Variable = variable;
        if (active) r.PausedReason = null;
        if (r.RemainingCount == 0) r.Active = false;
        if (reschedule)
        {
            r.NextDate = FirstOccurrence(r.Freq, r.Day, today ?? Today, r.Anchor);
            if (r.StartsOn is DateOnly so && so > (today ?? Today)) r.StartsOn = r.NextDate; // not started yet → starts on the new schedule
        }
        Touch(state, r);
        return r;
    }

    /// <summary>Soft-deletes the rule; posted transactions are kept.</summary>
    public bool DeleteRecurring(WafraState state, string id)
    {
        var r = Find(state.Recurring, id);
        if (r is null) return false;
        SoftDelete(state, r);
        return true;
    }

    /// <summary>
    /// Posts every missed occurrence with NextDate ≤ today (catch-up) with ids rec_&lt;recurringId&gt;_&lt;yyyy-MM-dd&gt;,
    /// so running it twice never duplicates. RemainingCount decrements per occurrence (deactivates at 0).
    /// Goal-kind rules post GoalTx deposits. Returns the posted records.
    /// W07: the schedule advances only after a successful post or when that occurrence id already exists. A failure
    /// (e.g. wallet/category/goal gone) pauses the rule: Active = false, PausedReason = the err_* code, NextDate stays on
    /// the failed occurrence (the briefing shows brief_recurring_paused). Re-activating it resumes the catch-up.
    /// </summary>
    public List<PostedRecurring> PostDueRecurring(WafraState state, DateOnly? today = null) => CatchUpRecurring(state, today).Posted;

    /// <summary>
    /// W28: same as PostDueRecurring, plus StateChanged = true whenever anything was mutated (a record posted, a schedule cursor
    /// advanced — e.g. variable income or an already-posted occurrence — or a rule auto-paused/finished). Hosts persist on
    /// StateChanged, not on Posted.Count.
    /// </summary>
    public CatchUpResult CatchUpRecurring(WafraState state, DateOnly? today = null)
    {
        var t0 = today ?? Today;
        var posted = new List<PostedRecurring>();
        var anyChanged = false;
        foreach (var r in Live(state.Recurring).ToList())
        {
            if (!r.Active || r.NextDate == default) continue;
            var guard = 0; var changed = false;
            while (r.Active && r.NextDate <= t0 && guard++ < 2000)
            {
                changed = true;
                if (r.RemainingCount is int rc0 && rc0 <= 0) { r.Active = false; break; }
                if (r.Variable) { r.NextDate = NextOccurrence(r.Freq, r.Day, r.NextDate); continue; } // never auto-posted (see LogVariableIncome)
                var id = "rec_" + r.Id + "_" + r.NextDate.ToIso();
                var created = false;
                try
                {
                    if (r.Kind == RecurringKind.Goal)
                    {
                        if (FindAny(state.GoalTx, id) is null)
                        {
                            var g = Find(state.Goals, r.GoalId);
                            if (g is null || g.Archived) throw Fail(ErrorCodes.Goal);
                            if (GetWallet(state, r.WalletId) is null) throw Fail(ErrorCodes.Wallet);
                            var gt = AddRecord(state, state.GoalTx, new GoalTx
                            {
                                Id = id, GoalId = g.Id, Amount = r.Amount, Date = r.NextDate, Note = r.Note, WalletId = r.WalletId,
                                RecurringId = r.Id, Created = NowStamp(),
                            });
                            posted.Add(new PostedRecurring(gt.Id, gt.Date, gt.Amount, null, gt));
                            created = true;
                        }
                    }
                    else if (FindAny(state.Tx, id) is null)
                    {
                        var tx = AddTx(state, new TxInput
                        {
                            Id = id, Type = r.Type ?? (TxType)(-1), Amount = r.Amount, CatId = r.CatId, Note = r.Note, Date = r.NextDate,
                            WalletId = r.WalletId, MemberId = r.MemberId, RecurringId = r.Id,
                        })!;
                        posted.Add(new PostedRecurring(tx.Id, tx.Date, tx.Amount, tx, null));
                        created = true;
                    }
                }
                catch (DomainException e)
                {
                    r.Active = false; r.PausedReason = e.Code; // do NOT advance: the occurrence is retried after re-activation
                    break;
                }
                // W38: one owner of installment consumption. Only a post created here consumes one; an occurrence that already has a
                // record (live or deleted) was settled by whoever created it or by the merge (ReconcileRecurringCursors): skipped free.
                if (created && r.RemainingCount is int rc) { r.RemainingCount = rc - 1; if (rc - 1 <= 0) r.Active = false; }
                r.NextDate = NextOccurrence(r.Freq, r.Day, r.NextDate);
            }
            if (changed) { Touch(state, r); anyChanged = true; }
        }
        return new CatchUpResult(posted, anyChanged || posted.Count > 0);
    }

    // ================================================================ goals
    public static IEnumerable<Goal> ActiveGoals(WafraState state) => Live(state.Goals).Where(g => !g.Archived);

    private static Recurring? GoalRecurring(WafraState state, string goalId) =>
        Live(state.Recurring).FirstOrDefault(r => r.Kind == RecurringKind.Goal && r.GoalId == goalId);

    /// <summary>AutoMonthly &gt; 0 also creates a monthly goal-recurring (first deposit today or the next AutoDay).</summary>
    public Goal AddGoal(WafraState state, GoalInput input, DateOnly? today = null)
    {
        if (ActiveGoals(state).Count() >= Limits.FreeGoals && !HasPro(state)) throw Fail(ErrorCodes.ProRequired);
        var name = CleanText(input.Name);
        if (name.Length == 0) throw Fail(ErrorCodes.Goal);
        decimal target;
        try { target = Amount(state, input.Target); } catch (DomainException) { throw Fail(ErrorCodes.Goal); }
        decimal auto = 0;
        if (input.AutoMonthly is decimal am && am != 0)
        {
            auto = Amount(state, am);
            RecurringLimitCheck(state);
        }
        var walletId = !string.IsNullOrEmpty(input.WalletId) ? WalletOrDefault(state, input.WalletId) : null;
        var g = new Goal
        {
            Id = Uid(), Name = name, Icon = string.IsNullOrEmpty(input.Icon) ? "🎯" : input.Icon, Target = target,
            Created = NowStamp(), Archived = false, Deadline = input.Deadline, WalletId = walletId,
            AutoMonthly = auto > 0 ? auto : null,
        };
        AddRecord(state, state.Goals, g);
        if (auto > 0)
            AddRecurringCore(state, new RecurringInput
            {
                Kind = RecurringKind.Goal, GoalId = g.Id, Amount = auto, Freq = RecurrenceFreq.Monthly, Day = input.AutoDay,
                WalletId = walletId, StartDate = today ?? Today, Note = name,
            }, today, skipLimit: true);
        return g;
    }

    public Goal UpdateGoal(WafraState state, string goalId, GoalPatch patch, DateOnly? today = null)
    {
        var g = Find(state.Goals, goalId) ?? throw Fail(ErrorCodes.Goal);
        var name = g.Name;
        if (patch.Name is not null) { name = CleanText(patch.Name); if (name.Length == 0) throw Fail(ErrorCodes.Goal); }
        var icon = patch.Icon is not null ? (patch.Icon.Length > 0 ? patch.Icon : "🎯") : g.Icon;
        var target = g.Target;
        if (patch.Target is decimal t) { try { target = Amount(state, t); } catch (DomainException) { throw Fail(ErrorCodes.Goal); } }
        var deadline = patch.Deadline.IsSet ? patch.Deadline.Value : g.Deadline;
        var walletId = g.WalletId;
        if (patch.WalletId.IsSet) walletId = string.IsNullOrEmpty(patch.WalletId.Value) ? null : WalletOrDefault(state, patch.WalletId.Value);
        var archived = g.Archived;
        if (patch.Archived is bool arch)
        {
            if (!arch && g.Archived && ActiveGoals(state).Count() >= Limits.FreeGoals && !HasPro(state)) throw Fail(ErrorCodes.ProRequired);
            archived = arch;
        }
        var rec = GoalRecurring(state, goalId);
        var autoMonthly = g.AutoMonthly;
        if (patch.AutoMonthly.IsSet)
        {
            var auto = patch.AutoMonthly.Value is decimal v && v != 0 ? Amount(state, v) : 0;
            if (auto > 0 && rec is null) RecurringLimitCheck(state);
            autoMonthly = auto > 0 ? auto : null;
        }
        g.Name = name; g.Icon = icon; g.Target = target; g.Deadline = deadline; g.WalletId = walletId; g.Archived = archived;
        g.AutoMonthly = autoMonthly;
        Touch(state, g);
        if (patch.AutoMonthly.IsSet)
        {
            if (g.AutoMonthly is null && rec is not null) DeleteRecurring(state, rec.Id);
            else if (g.AutoMonthly is decimal am && rec is not null)
            {
                rec.Amount = am;
                if (g.WalletId is not null) rec.WalletId = g.WalletId;
                Touch(state, rec);
            }
            else if (g.AutoMonthly is decimal am2)
                AddRecurringCore(state, new RecurringInput
                {
                    Kind = RecurringKind.Goal, GoalId = g.Id, Amount = am2, Freq = RecurrenceFreq.Monthly, WalletId = g.WalletId,
                    StartDate = today ?? Today, Note = g.Name,
                }, today, skipLimit: true);
        }
        return g;
    }

    /// <summary>Soft-deletes the goal, its contributions and its auto-saving rule.</summary>
    public bool DeleteGoal(WafraState state, string goalId)
    {
        var g = Find(state.Goals, goalId);
        if (g is null) return false;
        SoftDelete(state, g);
        foreach (var t in Live(state.GoalTx).Where(t => t.GoalId == goalId).ToList()) SoftDelete(state, t);
        foreach (var r in Live(state.Recurring).Where(r => r.Kind == RecurringKind.Goal && r.GoalId == goalId).ToList()) SoftDelete(state, r);
        return true;
    }

    public static decimal GoalSaved(WafraState state, string goalId)
    {
        var c = Cur(state);
        return Money.FromMinor(Live(state.GoalTx).Where(t => t.GoalId == goalId).Sum(t => Money.ToMinor(t.Amount, c)), c);
    }

    /// <summary>amount &gt; 0 deposits (money leaves walletId), &lt; 0 withdraws (returns to walletId); cannot go below 0.</summary>
    public GoalTx Contribute(WafraState state, string goalId, decimal amount, DateOnly? date = null, string? walletId = null, string? note = null)
    {
        var g = Find(state.Goals, goalId) ?? throw Fail(ErrorCodes.Goal);
        var c = Cur(state);
        var a = Money.ParseSigned(amount, c);
        if (a == 0) throw Fail(ErrorCodes.Amount);
        var d = date ?? Today;
        var w = string.IsNullOrEmpty(walletId) ? g.WalletId : walletId;
        if (!string.IsNullOrEmpty(w) && GetWallet(state, w) is null) throw Fail(ErrorCodes.Wallet);
        if (a < 0 && Money.ToMinor(GoalSaved(state, goalId), c) + Money.ToMinor(a, c) < 0) throw Fail(ErrorCodes.WithdrawExceeds);
        var t = new GoalTx { Id = Uid(), GoalId = goalId, Amount = a, Date = d, Note = CleanText(note), WalletId = string.IsNullOrEmpty(w) ? null : w };
        return AddRecord(state, state.GoalTx, t);
    }

    /// <summary>Whole months until the deadline; a started partial month counts as one; 0 if past.</summary>
    public static int MonthsUntil(DateOnly from, DateOnly to)
    {
        if (to <= from) return 0;
        return (to.Year - from.Year) * 12 + (to.Month - from.Month) + (to.Day > from.Day ? 1 : 0);
    }

    /// <summary>
    /// Status: Done | NoDeadline | Behind (saved &lt; target × (elapsed/total − 5%)) | OnTrack.
    /// Elapsed time runs from the goal's Created (local date) to the deadline.
    /// </summary>
    public GoalProgress GoalProgress(WafraState state, string goalId, DateOnly? today = null)
    {
        var g = Find(state.Goals, goalId) ?? throw Fail(ErrorCodes.Goal);
        var c = Cur(state); var t0 = today ?? Today;
        var savedM = Money.ToMinor(GoalSaved(state, goalId), c); var targetM = Money.ToMinor(g.Target, c);
        var saved = Money.FromMinor(savedM, c); var remaining = Money.FromMinor(Math.Max(0, targetM - savedM), c);
        var ratio = targetM > 0 ? (double)savedM / targetM : 0;
        var pct = Math.Min(100m, (decimal)JsRound(ratio * 1000) / 10m);
        var milestone = ratio >= 1 ? 100 : ratio >= 0.75 ? 75 : ratio >= 0.5 ? 50 : ratio >= 0.25 ? 25 : 0;
        int? monthsLeft = null; decimal? monthlyNeeded = null, expected = null; GoalStatus status;
        if (g.Deadline is DateOnly dl)
        {
            var ml = MonthsUntil(t0, dl); monthsLeft = ml;
            var need = targetM - Math.Min(savedM, targetM); var div = Math.Max(1, ml);
            monthlyNeeded = Money.FromMinor((need + div - 1) / div, c);
            var start = IsoDate.LocalDateOfStamp(g.Created) ?? t0;
            var total = IsoDate.DaysBetween(start, dl); var elapsed = IsoDate.DaysBetween(start, t0);
            var frac = total <= 0 ? 1.0 : Math.Max(0, Math.Min(1, (double)elapsed / total));
            expected = Money.FromMinor((long)JsRound(targetM * frac), c);
            status = ratio >= 1 ? GoalStatus.Done : (savedM < targetM * (frac - 0.05) ? GoalStatus.Behind : GoalStatus.OnTrack);
        }
        else status = ratio >= 1 ? GoalStatus.Done : GoalStatus.NoDeadline;
        return new GoalProgress(saved, g.Target, Money.Normalize(pct), remaining, monthsLeft, monthlyNeeded, status, expected, milestone);
    }
}
