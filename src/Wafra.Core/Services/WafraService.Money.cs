using System.Text;
using System.Text.RegularExpressions;

namespace Wafra.Core;

public sealed partial class WafraService
{
    // ================================================================ debts
    public static IEnumerable<Debt> OpenDebts(WafraState state) => Live(state.Debts).Where(d => !d.Closed);

    /// <summary>Lent = they owe me; Borrowed = I owe them.</summary>
    public Debt AddDebt(WafraState state, DebtInput input)
    {
        if (OpenDebts(state).Count() >= Limits.FreeDebts && !HasPro(state)) throw Fail(ErrorCodes.ProRequired);
        var person = CleanText(input.Person);
        if (person.Length == 0 || input.Direction is not (DebtDirection.Lent or DebtDirection.Borrowed)) throw Fail(ErrorCodes.Debt);
        var amount = Amount(state, input.Amount);
        var d = new Debt
        {
            Id = Uid(), Person = person, Phone = CleanText(input.Phone), Direction = input.Direction.Value, Amount = amount,
            Date = input.Date ?? Today, DueDate = input.DueDate, Note = CleanText(input.Note), Closed = false,
            WalletId = string.IsNullOrEmpty(input.WalletId) ? null : WalletOrDefault(state, input.WalletId),
        };
        return AddRecord(state, state.Debts, d);
    }

    public static decimal DebtOutstanding(WafraState state, string debtId)
    {
        var d = Find(state.Debts, debtId) ?? throw Fail(ErrorCodes.Debt);
        var c = Cur(state);
        var m = Money.ToMinor(d.Amount, c) - Live(state.DebtPayments).Where(p => p.DebtId == debtId).Sum(p => Money.ToMinor(p.Amount, c));
        return Money.FromMinor(Math.Max(0, m), c);
    }

    /// <summary>Records a (partial) repayment; auto-closes at 0; more than outstanding (or closed) → err_overpay.</summary>
    public DebtPayment PayDebt(WafraState state, string debtId, decimal amount, DateOnly? date = null, string? walletId = null)
    {
        var d = Find(state.Debts, debtId) ?? throw Fail(ErrorCodes.Debt);
        var c = Cur(state); var a = Amount(state, amount);
        var outM = Money.ToMinor(DebtOutstanding(state, debtId), c);
        if (d.Closed || Money.ToMinor(a, c) > outM) throw Fail(ErrorCodes.Overpay);
        var p = new DebtPayment { Id = Uid(), DebtId = debtId, Amount = a, Date = date ?? Today };
        var w = string.IsNullOrEmpty(walletId) ? d.WalletId : walletId;
        if (!string.IsNullOrEmpty(w)) p.WalletId = WalletOrDefault(state, w);
        AddRecord(state, state.DebtPayments, p);
        if (Money.ToMinor(a, c) == outM) { d.Closed = true; Touch(state, d); }
        return p;
    }

    /// <summary>Soft-deletes the debt and its payments.</summary>
    public bool DeleteDebt(WafraState state, string debtId)
    {
        var d = Find(state.Debts, debtId);
        if (d is null) return false;
        SoftDelete(state, d);
        foreach (var p in Live(state.DebtPayments).Where(p => p.DebtId == debtId).ToList()) SoftDelete(state, p);
        return true;
    }

    /// <summary>Open debts only. Overdue sorted by days overdue (desc).</summary>
    public DebtsSummary DebtsSummary(WafraState state, DateOnly? today = null)
    {
        var c = Cur(state); var t0 = today ?? Today;
        long owed = 0, owe = 0;
        var overdue = new List<OverdueDebt>();
        foreach (var d in OpenDebts(state))
        {
            var o = DebtOutstanding(state, d.Id);
            if (d.Direction == DebtDirection.Lent) owed += Money.ToMinor(o, c); else owe += Money.ToMinor(o, c);
            if (d.DueDate is DateOnly due && due < t0 && o > 0)
                overdue.Add(new OverdueDebt(d.Id, d.Person, d.Direction, o, due, IsoDate.DaysBetween(due, t0)));
        }
        return new DebtsSummary(Money.FromMinor(owed, c), Money.FromMinor(owe, c), overdue.OrderByDescending(o => o.DaysOverdue).ToList());
    }

    private static readonly Dictionary<string, string> CurAr = new()
    {
        ["JOD"] = "دينار", ["USD"] = "دولار", ["EGP"] = "جنيه", ["SAR"] = "ريال", ["AED"] = "درهم",
        ["KWD"] = "دينار كويتي", ["BHD"] = "دينار بحريني", ["OMR"] = "ريال عماني",
    };

    /// <summary>wa.me digits: strips non-digits and a leading 00; Jordanian 07XXXXXXXX → 9627XXXXXXXX.</summary>
    public static string WaDigits(string? phone)
    {
        var sb = new StringBuilder();
        foreach (var ch in phone ?? "")
            if (ch is (>= '0' and <= '9') or (>= '٠' and <= '٩') or (>= '۰' and <= '۹')) sb.Append(ch);
        var p = Money.NormalizeDigits(sb.ToString());
        if (p.StartsWith("00")) p = p[2..];
        if (Regex.IsMatch(p, "^07[0-9]{8}$")) p = "962" + p[1..];
        return p;
    }

    /// <summary>JS encodeURIComponent (UTF-8, keeps A-Z a-z 0-9 - _ . ! ~ * ' ( )).</summary>
    public static string EncodeUriComponent(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var ch = (char)b;
            if (b < 128 && (char.IsAsciiLetterOrDigit(ch) || "-_.!~*'()".Contains(ch))) sb.Append(ch);
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    /// <summary>https://wa.me/&lt;digits|empty&gt;?text=&lt;polite AR/EN message with outstanding amount and due date&gt;.</summary>
    public static string WhatsAppReminder(WafraState state, string debtId, string? lang = null)
    {
        var d = Find(state.Debts, debtId) ?? throw Fail(ErrorCodes.Debt);
        var c = Cur(state); var l = lang ?? (string.IsNullOrEmpty(state.Settings.Lang) ? "ar" : state.Settings.Lang);
        var amt = Money.Format(DebtOutstanding(state, debtId), c);
        var due = d.DueDate?.ToIso();
        string text;
        if (l == "ar")
        {
            var m = amt + " " + (CurAr.TryGetValue(c, out var n) ? n : c);
            text = d.Direction == DebtDirection.Lent
                ? "مرحباً " + d.Person + "، تذكير لطيف بخصوص مبلغ " + m + (due is not null ? " وكان موعد سداده " + due : "") + ". شكراً لك 🌷"
                : "مرحباً " + d.Person + "، حابب أطمنك إني ما نسيت مبلغ " + m + " اللي عليّ" + (due is not null ? "، وإن شاء الله بسدده قبل " + due : "") + ". شكراً لك 🌷";
        }
        else
        {
            var m = amt + " " + c;
            text = d.Direction == DebtDirection.Lent
                ? "Hi " + d.Person + ", a friendly reminder about the " + m + (due is not null ? " that was due on " + due : "") + ". Thank you!"
                : "Hi " + d.Person + ", just letting you know I haven't forgotten the " + m + " I owe you" + (due is not null ? "; I will settle it by " + due : "") + ". Thank you!";
        }
        return "https://wa.me/" + WaDigits(d.Phone) + "?text=" + EncodeUriComponent(text);
    }

    // ================================================================ assets & gold
    private static void CheckAsset(Asset a)
    {
        if (!Enum.IsDefined(a.Kind) || string.IsNullOrEmpty(a.Name)) throw Fail(ErrorCodes.Asset);
        if (a.Kind == AssetKind.Gold)
        {
            if (!(a.Grams is decimal g && g > 0 && g < 1_000_000m) || a.Karat is not (24 or 21 or 18)) throw Fail(ErrorCodes.Asset);
        }
        else if (!(a.Value is decimal v && v >= 0)) throw Fail(ErrorCodes.Asset);
    }

    private static decimal AssetAmount(decimal v, string cur)
    {
        try { return Money.ParseAmount(v, cur); } catch (DomainException) { throw Fail(ErrorCodes.Asset); }
    }

    private static Asset AssetFields(WafraState state, AssetInput input, Asset baseAsset)
    {
        var a = baseAsset.CloneAs<Asset>();
        var c = Cur(state);
        if (input.Kind is AssetKind k) a.Kind = k;
        if (input.Name is not null) a.Name = CleanText(input.Name);
        if (input.Grams is decimal g) a.Grams = AssetAmount(g, "JOD");
        if (input.Karat is int kt) a.Karat = kt;
        if (input.Value is decimal v) a.Value = AssetAmount(v, c);
        if (input.PurchaseValue is decimal pv) a.PurchaseValue = AssetAmount(pv, c);
        if (input.Date is DateOnly d) a.Date = d;
        if (input.Note is not null) a.Note = CleanText(input.Note);
        if (a.Kind == AssetKind.Gold) a.Value = null; else { a.Grams = null; a.Karat = null; }
        return a;
    }

    /// <summary>Pro feature (Limits.FreeAssets = 0). Kind required; gold needs Grams + Karat (24/21/18), others Value.</summary>
    public Asset AddAsset(WafraState state, AssetInput input)
    {
        if (Live(state.Assets).Count() >= Limits.FreeAssets && !HasPro(state)) throw Fail(ErrorCodes.ProRequired);
        if (input.Kind is null) throw Fail(ErrorCodes.Asset);
        var a = AssetFields(state, input, new Asset { Id = Uid(), Note = "", Date = Today });
        a.Date = input.Date ?? Today;
        CheckAsset(a);
        return AddRecord(state, state.Assets, a);
    }

    public Asset UpdateAsset(WafraState state, string id, AssetInput patch)
    {
        var a = Find(state.Assets, id) ?? throw Fail(ErrorCodes.NotFound);
        var n = AssetFields(state, patch, a);
        CheckAsset(n);
        a.Kind = n.Kind; a.Name = n.Name; a.Grams = n.Grams; a.Karat = n.Karat; a.Value = n.Value;
        a.PurchaseValue = n.PurchaseValue; a.Date = n.Date; a.Note = n.Note;
        Touch(state, a);
        return a;
    }

    public bool DeleteAsset(WafraState state, string id)
    {
        var a = Find(state.Assets, id);
        if (a is null) return false;
        SoftDelete(state, a);
        return true;
    }

    /// <summary>Gold: grams × Settings.GoldPrices[karat]; others: Value.</summary>
    public static decimal AssetValue(WafraState state, Asset asset)
    {
        var c = Cur(state);
        if (asset.Kind == AssetKind.Gold)
        {
            var price = state.Settings.GoldPrices?[asset.Karat ?? 0] ?? 0;
            return Money.FromMinor((long)Math.Round((asset.Grams ?? 0) * Money.ToMinor(price, c), 0, MidpointRounding.AwayFromZero), c);
        }
        return Money.Round(asset.Value ?? 0, c);
    }

    public static decimal AssetValue(WafraState state, string assetId) =>
        AssetValue(state, Find(state.Assets, assetId) ?? throw Fail(ErrorCodes.NotFound));

    /// <summary>Per-gram prices in the app currency (partial update ok).</summary>
    public GoldPrices SetGoldPrices(WafraState state, GoldPricesInput prices, DateOnly? date = null)
    {
        var next = state.Settings.GoldPrices?.Clone() ?? new GoldPrices();
        var c = Cur(state);
        if (prices.K24 is decimal a) next.K24 = Money.ParseAmount(a, c);
        if (prices.K21 is decimal b) next.K21 = Money.ParseAmount(b, c);
        if (prices.K18 is decimal d) next.K18 = Money.ParseAmount(d, c);
        state.Settings.GoldPrices = next;
        state.Settings.GoldPricesUpdated = date ?? Today;
        return next;
    }

    // ================================================================ installment loans
    /// <summary>
    /// Creates the loan + a monthly recurring (category cat_loan, anchor day = StartDate's day, RemainingCount).
    /// Installments dated before today are assumed paid outside Wafra unless PaidInstallments is given. Counts toward the recurring limit.
    /// </summary>
    public Loan AddInstallmentLoan(WafraState state, LoanInput input, DateOnly? today = null)
    {
        RecurringLimitCheck(state);
        var name = CleanText(input.Name);
        var total = input.TotalMonths;
        if (name.Length == 0 || total < 1 || total > 600 || input.StartDate is null) throw Fail(ErrorCodes.Loan);
        decimal pay;
        try { pay = Amount(state, input.MonthlyPayment); } catch (DomainException) { throw Fail(ErrorCodes.Loan); }
        var walletId = WalletOrDefault(state, input.WalletId);
        if (FindAny(state.Categories, "cat_loan") is null)
            AddRecord(state, state.Categories, DefaultCategories().First(c => c.Id == "cat_loan"));
        var t0 = today ?? Today;
        var start = input.StartDate.Value;
        var anchor = start.Day; var first = start; int paid;
        if (input.PaidInstallments is null)
        {
            paid = 0;
            while (paid < total && first < t0) { paid++; first = NextOccurrence(RecurrenceFreq.Monthly, anchor, first); }
        }
        else
        {
            paid = input.PaidInstallments.Value;
            if (paid < 0 || paid > total) throw Fail(ErrorCodes.Loan);
            for (var i = 0; i < paid; i++) first = NextOccurrence(RecurrenceFreq.Monthly, anchor, first);
        }
        var loanId = Uid();
        var r = AddRecurringCore(state, new RecurringInput
        {
            Type = TxType.Expense, CatId = "cat_loan", Amount = pay, Freq = RecurrenceFreq.Monthly, Day = anchor, StartDate = first,
            WalletId = walletId, Note = name, RemainingCount = total - paid, LoanId = loanId,
        }, t0, skipLimit: true);
        var loan = new Loan
        {
            Id = loanId, Name = name, Lender = CleanText(input.Lender), MonthlyPayment = pay, TotalMonths = total, StartDate = start,
            WalletId = walletId, CatId = "cat_loan", RecurringId = r.Id,
        };
        return AddRecord(state, state.Loans, loan);
    }

    /// <summary>MonthlyPayment × installments not yet posted.</summary>
    public static decimal LoanRemaining(WafraState state, string loanId)
    {
        var l = Find(state.Loans, loanId) ?? throw Fail(ErrorCodes.NotFound);
        var c = Cur(state);
        var r = Find(state.Recurring, l.RecurringId);
        long left = r is not null ? (r.RemainingCount ?? 0)
            : Math.Max(0, l.TotalMonths - Live(state.Tx).Count(t => t.RecurringId == l.RecurringId));
        return Money.FromMinor(Money.ToMinor(l.MonthlyPayment, c) * left, c);
    }

    /// <summary>Soft-deletes the loan and its recurring rule (posted installments stay).</summary>
    public bool DeleteLoan(WafraState state, string loanId)
    {
        var l = Find(state.Loans, loanId);
        if (l is null) return false;
        DeleteRecurring(state, l.RecurringId);
        SoftDelete(state, l);
        return true;
    }

    // ================================================================ net worth & briefing
    /// <summary>{wallets, assets, goals, receivables, payables, loans, total}; wallet balances as of asOf (null = all rows).</summary>
    public static NetWorth NetWorth(WafraState state, DateOnly? asOf = null)
    {
        var c = Cur(state);
        long w = 0, a = 0, g = 0, rec = 0, pay = 0, loans = 0;
        foreach (var x in Live(state.Wallets)) w += Money.ToMinor(WalletBalance(state, x.Id, asOf), c);
        foreach (var x in Live(state.Assets)) a += Money.ToMinor(AssetValue(state, x), c);
        foreach (var x in Live(state.Goals)) g += Money.ToMinor(GoalSaved(state, x.Id), c);
        foreach (var d in OpenDebts(state))
        {
            var o = Money.ToMinor(DebtOutstanding(state, d.Id), c);
            if (d.Direction == DebtDirection.Lent) rec += o; else pay += o;
        }
        foreach (var l in Live(state.Loans)) loans += Money.ToMinor(LoanRemaining(state, l.Id), c);
        return new NetWorth(Money.FromMinor(w, c), Money.FromMinor(a, c), Money.FromMinor(g, c), Money.FromMinor(rec, c),
            Money.FromMinor(pay, c), Money.FromMinor(loans, c), Money.FromMinor(w + a + g + rec - pay - loans, c));
    }

    /// <summary>
    /// Up to 5 items sorted by severity then date; the 'safe' item is always included. See <see cref="BriefingItem"/> for params.
    /// Bills = active recurring expenses (incl. loan installments) with NextDate ≤ today+7; debts due within 3 days or overdue;
    /// budget alerts (&gt;100% over, ≥80% near; monthly-kind categories only when over); goals behind; recurring posted today.
    /// </summary>
    public List<BriefingItem> TodayBriefing(WafraState state, DateOnly? today = null, string? lang = null)
    {
        var t0 = today ?? Today; var c = Cur(state); var l = lang ?? (string.IsNullOrEmpty(state.Settings.Lang) ? "ar" : state.Settings.Lang);
        var items = new List<BriefingItem>();
        foreach (var r in Live(state.Recurring))
        {
            if (!r.Active || r.Kind == RecurringKind.Goal || r.Type != TxType.Expense || r.NextDate == default) continue;
            var days = IsoDate.DaysBetween(t0, r.NextDate);
            if (days > 7) continue;
            days = Math.Max(0, days);
            var catName = CategoryName(state, r.CatId, l);
            items.Add(new BriefingItem(BriefingKind.Bill, days <= 1 ? Severity.High : days <= 3 ? Severity.Med : Severity.Low,
                days == 0 ? BriefingKeys.BillToday : days == 1 ? BriefingKeys.BillTomorrow : BriefingKeys.BillSoon,
                new Dictionary<string, object?>
                {
                    ["name"] = string.IsNullOrEmpty(r.Note) ? catName : r.Note, ["catName"] = catName, ["amount"] = r.Amount,
                    ["currency"] = c, ["date"] = r.NextDate, ["days"] = days, ["recurringId"] = r.Id,
                }, r.NextDate));
        }
        foreach (var r in Live(state.Recurring))
        {
            if (r.Active || r.PausedReason is null) continue;
            var catName = r.Kind == RecurringKind.Goal ? Find(state.Goals, r.GoalId)?.Name ?? "" : CategoryName(state, r.CatId, l);
            items.Add(new BriefingItem(BriefingKind.RecurringPaused, Severity.High, BriefingKeys.RecurringPaused,
                new Dictionary<string, object?>
                {
                    ["name"] = string.IsNullOrEmpty(r.Note) ? catName : r.Note, ["reason"] = r.PausedReason, ["date"] = r.NextDate,
                    ["recurringId"] = r.Id,
                }, r.NextDate));
        }
        foreach (var d in OpenDebts(state))
        {
            if (d.DueDate is not DateOnly due) continue;
            var days = IsoDate.DaysBetween(t0, due);
            if (days > 3) continue;
            var over = days < 0;
            var key = "brief_debt_" + (d.Direction == DebtDirection.Lent ? "lent" : "borrowed") + (over ? "_overdue" : "_due");
            items.Add(new BriefingItem(BriefingKind.Debt, days <= 0 ? Severity.High : Severity.Med, key,
                new Dictionary<string, object?>
                {
                    ["person"] = d.Person, ["amount"] = DebtOutstanding(state, d.Id), ["currency"] = c, ["date"] = due,
                    ["days"] = days, ["debtId"] = d.Id,
                }, due));
        }
        foreach (var b in MonthSummary(state, t0).ByCategory)
        {
            if (b.Pct is not decimal pct || pct < 80) continue;
            var bc = GetCategory(state, b.CatId);
            if (bc is not null && bc.Kind == CategoryKind.Monthly && pct <= 100) continue; // fixed bills hit 100% by design
            items.Add(new BriefingItem(BriefingKind.Budget, pct > 100 ? Severity.High : Severity.Med,
                pct > 100 ? BriefingKeys.BudgetOver : BriefingKeys.BudgetNear,
                new Dictionary<string, object?>
                {
                    ["catId"] = b.CatId, ["name"] = CategoryName(state, b.CatId, l), ["pct"] = pct, ["spent"] = b.Spent,
                    ["budget"] = b.Budget, ["currency"] = c,
                }, t0));
        }
        foreach (var g in ActiveGoals(state))
        {
            var p = GoalProgress(state, g.Id, t0);
            if (p.Status == GoalStatus.Behind)
                items.Add(new BriefingItem(BriefingKind.Goal, Severity.Med, BriefingKeys.GoalBehind,
                    new Dictionary<string, object?>
                    {
                        ["goalId"] = g.Id, ["name"] = g.Name, ["saved"] = p.Saved, ["expectedByNow"] = p.ExpectedByNow, ["currency"] = c,
                    }, g.Deadline ?? t0));
        }
        foreach (var (r, occ) in VariableIncomeDue(state, t0))
            items.Add(new BriefingItem(BriefingKind.Income, Severity.Med, BriefingKeys.IncomeCheck,
                new Dictionary<string, object?>
                {
                    ["name"] = SourceName(state, r), ["amount"] = r.Amount, ["currency"] = c, ["date"] = occ, ["occurrence"] = occ.ToIso(),
                    ["recurringId"] = r.Id, ["catId"] = r.CatId, ["memberId"] = r.MemberId, ["deepLink"] = IncomeCheckLink(r.Id, occ),
                }, occ));
        bool PostedToday(string? recurringId, DateOnly date, string? created) =>
            !string.IsNullOrEmpty(recurringId) && (date == t0 || IsoDate.LocalDateOfStamp(created) == t0);
        // Grouped by recurring rule: a catch-up that posted several occurrences of one rule shows that rule once ("name ×n").
        var ruleOrder = new List<string>(); var ruleName = new Dictionary<string, string>(); var ruleCount = new Dictionary<string, int>();
        void Posted(string rid, string name)
        {
            if (!ruleCount.ContainsKey(rid)) { ruleOrder.Add(rid); ruleName[rid] = name; ruleCount[rid] = 0; }
            ruleCount[rid]++;
        }
        foreach (var t in Live(state.Tx))
            if (t.Source != TxSources.Manual && PostedToday(t.RecurringId, t.Date, t.Created)) Posted(t.RecurringId!, string.IsNullOrEmpty(t.Note) ? CategoryName(state, t.CatId, l) : t.Note);
        foreach (var t in Live(state.GoalTx))
            if (PostedToday(t.RecurringId, t.Date, t.Created)) Posted(t.RecurringId!, Find(state.Goals, t.GoalId)?.Name ?? t.Note ?? "");
        if (ruleOrder.Count > 0)
        {
            var shown = ruleOrder.Take(3).ToList();
            items.Add(new BriefingItem(BriefingKind.Posted, Severity.Low, BriefingKeys.Posted,
                new Dictionary<string, object?>
                {
                    ["count"] = ruleOrder.Count, ["occurrences"] = ruleCount.Values.Sum(),
                    ["names"] = shown.Select(r => ruleCount[r] > 1 ? ruleName[r] + " ×" + ruleCount[r] : ruleName[r]).ToList(),
                    ["counts"] = shown.Select(r => ruleCount[r]).ToList(),
                }, t0));
        }
        var sorted = items.OrderBy(i => i.Severity).ThenBy(i => i.Date).Take(4).ToList();
        var sts = SafeToSpend(state, t0); var safe = sts.Amount;
        sorted.Add(new BriefingItem(BriefingKind.Safe, safe > 0 ? Severity.Low : Severity.Med, BriefingKeys.Safe,
            new Dictionary<string, object?> { ["amount"] = safe, ["currency"] = c, ["basis"] = sts.Basis, ["until"] = sts.NextIncome, ["days"] = sts.Days }, t0));
        return sorted.OrderBy(i => i.Severity).ThenBy(i => i.Date).ToList();
    }

    // ================================================================ pro (W12: signed entitlements)
    /// <summary>FNV-1a 32-bit over UTF-16 code units (kept for the deterministic demo seed; no longer used for Pro).</summary>
    public static uint Fnv1a(string str)
    {
        uint h = 0x811c9dc5;
        foreach (var ch in str) { h ^= ch; h = unchecked(h * 0x01000193); }
        return h;
    }

    /// <summary>Code-based Pro only (ignores the host override; limits use the instance <see cref="HasPro"/>).
    /// True only when Settings.ProCode was accepted by the IEntitlementVerifier in this session
    /// (ActivateProAsync or VerifyProAsync). A code typed into storage by hand is never Pro.</summary>
    public static bool IsPro(WafraState? state) =>
        state?.Settings is { } s && !string.IsNullOrEmpty(s.ProCode) && s.VerifiedProCode == s.ProCode;

    /// <summary>Parses + verifies a signed code; on success stores it and unlocks Pro. Invalid/unsigned → err_pro_code.</summary>
    public async Task<bool> ActivateProAsync(WafraState state, string? code)
    {
        if (!ProCode.TryParse(code, out var p) || _verifier is null || !await _verifier.VerifyAsync(p!.Payload, p.Signature).ConfigureAwait(false))
            throw Fail(ErrorCodes.ProCode);
        state.Settings.ProCode = p.Code;
        state.Settings.VerifiedProCode = p.Code;
        return true;
    }

    /// <summary>Re-verifies the stored code (call after loading; WafraSession.LoadAsync does). Returns IsPro.</summary>
    public async Task<bool> VerifyProAsync(WafraState state)
    {
        state.Settings.VerifiedProCode = null;
        if (!ProCode.TryParse(state.Settings.ProCode, out var p) || _verifier is null) return false;
        if (await _verifier.VerifyAsync(p!.Payload, p.Signature).ConfigureAwait(false)) { state.Settings.ProCode = p.Code; state.Settings.VerifiedProCode = p.Code; }
        return IsPro(state);
    }

    [Obsolete("W12: Pro codes are signed entitlements now. Use await core.ActivateProAsync(state, code).")]
    public static bool ActivatePro(WafraState state, string? code) =>
        throw new NotSupportedException("Use WafraService.ActivateProAsync (signed entitlements).");
}
