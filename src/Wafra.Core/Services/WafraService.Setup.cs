using System.Globalization;
using System.Text.Json;

namespace Wafra.Core;

/// <summary>v4: guided setup (wizard helpers + Home checklist), entry reminders and the on-device NotificationPlan.</summary>
public sealed partial class WafraService
{
    public const int MaxEntryReminders = 6;
    /// <summary>An entry reminder is skipped when the user logged a transaction within this window before it.</summary>
    public static readonly TimeSpan EntrySkipWindow = TimeSpan.FromHours(3);

    internal const string SetupSalaryId = "rec_setup_salary";
    internal const string SetupBillPrefix = "rec_setup_bill_";
    internal const string SetupLoanPrefix = "loan_setup_";
    internal const string SetupWalletPrefix = "w_setup_";
    internal const string SetupPartnerId = "m_partner";

    // ================================================================ settings defaults & migration
    public static NotificationSettings DefaultNotifications() =>
        new() { EntryReminders = new() { EntryReminderPresets.Evening.ToReminder() } };

    private static bool TryParseTime(string? s, out TimeOnly t) =>
        TimeOnly.TryParseExact(s, new[] { "HH:mm", "H:mm", "HH:mm:ss", "H:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out t);

    /// <summary>Fills notification defaults; maps the legacy notifications.nudgeTime into one entry reminder (er_evening).</summary>
    internal static void MigrateNotifications(Settings s)
    {
        s.Notifications ??= new NotificationSettings();
        var n = s.Notifications;
        TimeOnly? legacy = null;
        if (n.Extra is not null)
        {
            if (n.Extra.TryGetValue("nudgeTime", out var el) && el.ValueKind == JsonValueKind.String && TryParseTime(el.GetString(), out var lt))
                legacy = lt;
            n.Extra.Remove("nudgeTime");
            if (n.Extra.Count == 0) n.Extra = null;
        }
        if (n.EntryReminders is null)
        {
            var r = EntryReminderPresets.Evening.ToReminder();
            if (legacy is TimeOnly t) r.Time = t;
            n.EntryReminders = new() { r };
        }
        NormalizeEntryReminders(n.EntryReminders);
    }

    private static List<DayOfWeek> NormalizeDays(IEnumerable<DayOfWeek>? days) =>
        (days ?? EntryReminderPresets.AllDays).Where(d => Enum.IsDefined(d)).Distinct().OrderBy(d => d).ToList();

    /// <summary>Drops nulls, repairs empty/duplicate ids, normalizes Days (distinct, sorted), caps at MaxEntryReminders.</summary>
    private static void NormalizeEntryReminders(List<EntryReminder> list)
    {
        list.RemoveAll(r => (object?)r is null);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            var r = list[i];
            if (string.IsNullOrEmpty(r.Id) || seen.Contains(r.Id))
            {
                var k = i + 1; var id = "er_" + k;
                while (seen.Contains(id) || list.Any(x => x.Id == id)) id = "er_" + ++k;
                r.Id = id;
            }
            seen.Add(r.Id);
            r.Days = NormalizeDays(r.Days);
            r.Label = string.IsNullOrWhiteSpace(r.Label) ? null : CleanText(r.Label);
        }
        if (list.Count > MaxEntryReminders) list.RemoveRange(MaxEntryReminders, list.Count - MaxEntryReminders);
    }

    private static NotificationSettings Notif(WafraState state)
    {
        state.Settings.Notifications ??= DefaultNotifications();
        state.Settings.Notifications.EntryReminders ??= new() { EntryReminderPresets.Evening.ToReminder() };
        return state.Settings.Notifications;
    }

    // ================================================================ entry reminders
    /// <summary>Adds a reminder (Days default all 7). err_reminder when MaxEntryReminders exist, Days is empty or Id is taken.</summary>
    public static EntryReminder AddEntryReminder(WafraState state, TimeOnly time, IEnumerable<DayOfWeek>? days = null, string? label = null, string? id = null)
    {
        var list = Notif(state).EntryReminders!;
        var d = NormalizeDays(days);
        var rid = string.IsNullOrEmpty(id) ? "er_" + Uid() : id;
        if (list.Count >= MaxEntryReminders || d.Count == 0 || list.Any(r => r.Id == rid)) throw Fail(ErrorCodes.Reminder);
        var r = new EntryReminder { Id = rid, Time = time, Days = d, Enabled = true, Label = string.IsNullOrWhiteSpace(label) ? null : CleanText(label) };
        list.Add(r);
        return r;
    }

    /// <summary>Adds a preset (id = preset id); idempotent: an existing reminder with that id is re-enabled and returned.</summary>
    public static EntryReminder AddEntryReminderPreset(WafraState state, string presetId)
    {
        var p = EntryReminderPresets.All.FirstOrDefault(x => x.Id == presetId) ?? throw Fail(ErrorCodes.Reminder);
        var existing = Notif(state).EntryReminders!.FirstOrDefault(r => r.Id == p.Id);
        if (existing is not null) { existing.Enabled = true; return existing; }
        return AddEntryReminder(state, p.Time, null, null, p.Id);
    }

    /// <summary>Null arguments keep the current value; label "" clears it. err_reminder for an unknown id or empty days.</summary>
    public static EntryReminder UpdateEntryReminder(WafraState state, string id, TimeOnly? time = null, IEnumerable<DayOfWeek>? days = null,
        bool? enabled = null, string? label = null)
    {
        var r = Notif(state).EntryReminders!.FirstOrDefault(x => x.Id == id) ?? throw Fail(ErrorCodes.Reminder);
        var d = days is null ? r.Days : NormalizeDays(days);
        if (d.Count == 0) throw Fail(ErrorCodes.Reminder);
        r.Time = time ?? r.Time; r.Days = d; r.Enabled = enabled ?? r.Enabled;
        if (label is not null) r.Label = string.IsNullOrWhiteSpace(label) ? null : CleanText(label);
        return r;
    }

    public static bool DeleteEntryReminder(WafraState state, string id) =>
        Notif(state).EntryReminders!.RemoveAll(r => r.Id == id) > 0;

    // ================================================================ setup progress & checklist
    /// <summary>Records a completed (or skipped-through) wizard step; idempotent.</summary>
    public static void MarkSetupStep(WafraState state, string key)
    {
        state.Settings.SetupProgress ??= new();
        if (!string.IsNullOrEmpty(key) && !state.Settings.SetupProgress.Contains(key)) state.Settings.SetupProgress.Add(key);
    }

    public static bool IsSetupStepDone(WafraState state, string key) => state.Settings.SetupProgress?.Contains(key) == true;

    /// <summary>
    /// Home checklist, computed from the data: wallets (wizard step done, a non-zero opening balance or a user-added wallet),
    /// salary (an active recurring income), bills (an active recurring expense or a loan), budget (an expense category with a budget),
    /// goal (any live goal), partner (≥ 2 members), notifications (wizard step "notifications" marked by the host).
    /// The budget item links to the top-spending expense category of the last 30 days.
    /// </summary>
    public List<SetupChecklistItem> SetupChecklist(WafraState state, DateOnly? today = null)
    {
        var t0 = today ?? Today;
        var wallets = IsSetupStepDone(state, SetupSteps.Wallets) ||
            ActiveWallets(state).Any(w => w.OpeningBalance != 0 || (w.Id != "w_cash" && w.Id != "w_bank"));
        var salary = ActiveRecurring(state).Any(r => r.Kind == RecurringKind.Tx && r.Type == TxType.Income);
        var bills = ActiveRecurring(state).Any(r => r.Kind == RecurringKind.Tx && r.Type == TxType.Expense) || Live(state.Loans).Any();
        var budget = Live(state.Categories).Any(c => c.Type == TxType.Expense && !c.Archived && c.Budget > 0);
        var top = Live(state.Tx)
            .Where(t => t.Type == TxType.Expense && t.CatId is not null && t.Date <= t0 && t.Date > t0.AddDays(-30))
            .GroupBy(t => t.CatId!).Select(g => (Id: g.Key, Sum: g.Sum(t => t.Amount)))
            .OrderByDescending(x => x.Sum).ThenBy(x => x.Id, StringComparer.Ordinal).Select(x => x.Id).FirstOrDefault();
        return new()
        {
            new("wallets", wallets, "wafra://wallets"),
            new("salary", salary, "wafra://setup/income"),
            new("bills", bills, "wafra://setup/bills"),
            new("budget", budget, top is null ? "wafra://budget" : "wafra://budget/" + top),
            new("goal", ActiveGoals(state).Any(), "wafra://goals/new"),
            new("partner", Live(state.Settings.Members).Count() >= 2, "wafra://settings/household"),
            new("notifications", IsSetupStepDone(state, SetupSteps.Notifications), "wafra://settings/notifications"),
        };
    }

    /// <summary>Show the Home checklist card: not dismissed and at least one item open.</summary>
    public bool ShowSetupChecklist(WafraState state, DateOnly? today = null) =>
        !state.Settings.ChecklistDismissed && SetupChecklist(state, today).Any(i => !i.Done);

    // ================================================================ setup wizard helpers (idempotent, stable ids)
    private static string KindKey(WalletKind k) => k switch
    {
        WalletKind.Cash => "cash", WalletKind.Bank => "bank", WalletKind.Ewallet => "ewallet", _ => "card",
    };

    private static string DefaultWalletName(WalletKind k, bool ar) => k switch
    {
        WalletKind.Cash => ar ? "نقدي" : "Cash",
        WalletKind.Bank => ar ? "البنك" : "Bank",
        WalletKind.Ewallet => ar ? "محفظة إلكترونية" : "E-wallet",
        _ => ar ? "بطاقة" : "Card",
    };

    /// <summary>
    /// After a language change: the built-in Cash and Bank wallets (w_cash, w_bank) and the default member (m_me) follow the
    /// new language while they still carry the OTHER language's default name. Names the user typed are never touched.
    /// Returns true when something was renamed (the caller saves).
    /// </summary>
    public bool RelocalizeDefaultNames(WafraState state)
    {
        var ar = state.Settings.Lang != "en";
        var changed = false;
        foreach (var w in state.Wallets)
        {
            if (w.Deleted || (w.Id != "w_cash" && w.Id != "w_bank")) continue;
            if (w.Name == DefaultWalletName(w.Kind, !ar) && w.Name != DefaultWalletName(w.Kind, ar))
            {
                w.Name = DefaultWalletName(w.Kind, ar); Touch(state, w); changed = true;
            }
        }
        foreach (var m in state.Settings.Members)
        {
            if (m.Deleted || m.Id != "m_me") continue;
            var (from, to) = ar ? ("Me", "أنا") : ("أنا", "Me");
            if (m.Name == from) { m.Name = to; Touch(state, m); changed = true; }
        }
        return changed;
    }

    private static bool IsSetupWalletId(string id) => id == "w_cash" || id == "w_bank" || id.StartsWith(SetupWalletPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Step 3. Stable ids: the first cash wallet is w_cash, the first bank wallet w_bank, others w_setup_&lt;kind&gt;_&lt;n&gt;
    /// (n = position among that kind, 1-based). Re-running updates those wallets (name, kind, opening balance; un-archives/undeletes)
    /// and archives setup-managed wallets missing from the list. User-added wallets are untouched. Validates everything first
    /// (err_wallet, err_amount, err_pro_required) and marks step "wallets".
    /// </summary>
    public List<Wallet> ApplySetupWallets(WafraState state, IReadOnlyList<SetupWallet> wallets)
    {
        if (wallets is null || wallets.Count == 0) throw Fail(ErrorCodes.Wallet);
        var ar = state.Settings.Lang != "en"; var c = Cur(state);
        var perKind = new Dictionary<WalletKind, int>();
        var rows = new List<(string Id, WalletKind Kind, string Name, decimal Balance)>();
        foreach (var w in wallets)
        {
            if (w is null || !Enum.IsDefined(w.Kind)) throw Fail(ErrorCodes.Wallet);
            var n = perKind[w.Kind] = perKind.GetValueOrDefault(w.Kind) + 1;
            var id = n == 1 && w.Kind == WalletKind.Cash ? "w_cash" : n == 1 && w.Kind == WalletKind.Bank ? "w_bank"
                : SetupWalletPrefix + KindKey(w.Kind) + "_" + n;
            var name = CleanText(w.Name);
            if (name.Length == 0) name = DefaultWalletName(w.Kind, ar) + (n > 1 ? " " + n : "");
            rows.Add((id, w.Kind, name, Money.ParseSigned(w.Balance, c)));
        }

        var result = new List<Wallet>();
        foreach (var (id, kind, name, bal) in rows)
        {
            var w = FindAny(state.Wallets, id);
            if (w is null) { result.Add(AddRecord(state, state.Wallets, new Wallet { Id = id, Name = name, Kind = kind, OpeningBalance = bal, Icon = WalletIcon(kind) })); continue; }
            if (w.Kind != kind) w.Icon = WalletIcon(kind);
            w.Deleted = false; w.Archived = false; w.Name = name; w.Kind = kind; w.OpeningBalance = bal;
            w.Icon = string.IsNullOrEmpty(w.Icon) ? WalletIcon(kind) : w.Icon;
            Touch(state, w); result.Add(w);
        }
        var keep = rows.Select(r => r.Id).ToHashSet();
        foreach (var w in ActiveWallets(state).Where(w => IsSetupWalletId(w.Id) && !keep.Contains(w.Id)).ToList())
        {
            w.Archived = true; Touch(state, w);
        }
        MarkSetupStep(state, SetupSteps.Wallets);
        return result;
    }

    /// <summary>
    /// Step 4. Salary = monthly recurring income (id rec_setup_salary, cat_salary) on payday (1–31) into walletId (default first wallet).
    /// Re-running updates it; amount ≤ 0 removes it (returns null). Marks step "income". Only touches rec_setup_salary (other
    /// income sources are kept); see ApplySetupIncomes for several sources. Income never counts toward the free recurring limit.
    /// </summary>
    public Recurring? ApplySetupIncome(WafraState state, decimal amount, int payday, string? walletId = null, DateOnly? today = null)
    {
        var t0 = today ?? Today;
        if (amount <= 0)
        {
            var old = Find(state.Recurring, SetupSalaryId);
            if (old is not null) SoftDelete(state, old);
            MarkSetupStep(state, SetupSteps.Income);
            return null;
        }
        Amount(state, amount); CheckRecurringShape(RecurrenceFreq.Monthly, payday);
        CheckTypeCat(state, TxType.Income, "cat_salary");
        WalletOrDefault(state, walletId);
        var rule = UpsertSetupRecurring(state, SetupSalaryId, TxType.Income, "cat_salary", amount, payday, walletId, "", null, null, t0);
        MarkSetupStep(state, SetupSteps.Income);
        return rule;
    }

    private static readonly Dictionary<string, string> BillCategoryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["rent"] = "cat_rent", ["loan"] = "cat_loan", ["bills"] = "cat_bills", ["internet"] = "cat_bills", ["phone"] = "cat_bills",
        ["electricity"] = "cat_bills", ["water"] = "cat_bills", ["subs"] = "cat_subs", ["subscriptions"] = "cat_subs",
    };

    private static string BillCatId(string key) =>
        BillCategoryKeys.TryGetValue(key, out var id) ? id : key.StartsWith("cat_", StringComparison.Ordinal) ? key : "cat_" + key;

    private static string Slug(string key)
    {
        var k = key.StartsWith("cat_", StringComparison.Ordinal) ? key[4..] : key;
        var s = new string(k.ToLowerInvariant().Where(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '_').ToArray());
        return s.Length == 0 ? "bill" : s;
    }

    /// <summary>
    /// Step 5. Each row (Amount &gt; 0) becomes a monthly recurring expense with id rec_setup_bill_&lt;slug&gt;[_n] (slug = CatKey without
    /// "cat_", n = 2, 3… for repeated keys); a loan row also creates/updates Loan loan_setup_&lt;slug&gt;[_n] with Months installments left.
    /// Re-running updates in place; setup bills missing from the list (or with Amount ≤ 0) are removed (posted tx stay).
    /// Validates everything first (err_category, err_amount, err_recurring, err_wallet, err_loan, err_pro_required). Marks step "bills".
    /// </summary>
    public List<Recurring> ApplySetupBills(WafraState state, IReadOnlyList<SetupBill> bills, DateOnly? today = null)
    {
        var t0 = today ?? Today;
        bills ??= Array.Empty<SetupBill>();
        var perKey = new Dictionary<string, int>(StringComparer.Ordinal);
        var rows = new List<(string RecId, string? LoanId, SetupBill Bill, string CatId)>();
        foreach (var b in bills)
        {
            if (b is null || string.IsNullOrWhiteSpace(b.CatKey)) throw Fail(ErrorCodes.Category);
            var slug = Slug(b.CatKey.Trim());
            var n = perKey[slug] = perKey.GetValueOrDefault(slug) + 1;
            if (b.Amount <= 0) continue; // toggled off
            var catId = BillCatId(b.CatKey.Trim());
            var isLoan = catId == "cat_loan";
            if (!isLoan || FindAny(state.Categories, "cat_loan") is not null) CheckTypeCat(state, TxType.Expense, catId);
            Amount(state, b.Amount); CheckRecurringShape(RecurrenceFreq.Monthly, b.Day); WalletOrDefault(state, b.WalletId);
            if (isLoan && b.Months is not (>= 1 and <= 600)) throw Fail(ErrorCodes.Loan);
            var suffix = slug + (n > 1 ? "_" + n : "");
            rows.Add((SetupBillPrefix + suffix, isLoan ? SetupLoanPrefix + suffix : null, b, catId));
        }

        var keep = rows.Select(r => r.RecId).ToHashSet();
        foreach (var r in Live(state.Recurring).Where(r => r.Id.StartsWith(SetupBillPrefix, StringComparison.Ordinal) && !keep.Contains(r.Id)).ToList())
        {
            SoftDelete(state, r);
            foreach (var l in Live(state.Loans).Where(l => l.RecurringId == r.Id).ToList()) SoftDelete(state, l);
        }
        var result = new List<Recurring>();
        foreach (var (recId, loanId, b, catId) in rows)
        {
            if (loanId is not null && FindAny(state.Categories, "cat_loan") is null)
                AddRecord(state, state.Categories, DefaultCategories().First(c => c.Id == "cat_loan"));
            var note = CleanText(b.Name);
            var rule = UpsertSetupRecurring(state, recId, TxType.Expense, catId, b.Amount, b.Day, b.WalletId, note, loanId is null ? null : b.Months, loanId, t0);
            result.Add(rule);
            if (loanId is null) continue;
            var posted = Live(state.Tx).Count(t => t.RecurringId == recId);
            var loan = FindAny(state.Loans, loanId);
            var name = note.Length > 0 ? note : CategoryName(state, "cat_loan");
            if (loan is null)
            {
                AddRecord(state, state.Loans, new Loan
                {
                    Id = loanId, Name = name, Lender = "", MonthlyPayment = rule.Amount, TotalMonths = posted + b.Months!.Value,
                    StartDate = rule.NextDate, WalletId = rule.WalletId, CatId = "cat_loan", RecurringId = recId,
                });
            }
            else
            {
                if (loan.Deleted) loan.StartDate = rule.NextDate;
                loan.Deleted = false; loan.Name = name; loan.MonthlyPayment = rule.Amount; loan.TotalMonths = posted + b.Months!.Value;
                loan.WalletId = rule.WalletId; loan.CatId = "cat_loan"; loan.RecurringId = recId;
                Touch(state, loan);
            }
        }
        MarkSetupStep(state, SetupSteps.Bills);
        return result;
    }

    /// <summary>
    /// Step 6. Renames the current member to yourName (if given) and upserts the partner member (stable id m_partner);
    /// partnerName empty removes the partner. Marks step "household".
    /// </summary>
    public void ApplySetupHousehold(WafraState state, string? yourName, string? partnerName)
    {
        var me = CleanText(yourName); var partner = CleanText(partnerName);
        var p = FindAny(state.Settings.Members, SetupPartnerId);
        if (me.Length > 0) RenameMember(state, state.Settings.CurrentMemberId, me);
        if (partner.Length > 0)
        {
            if (p is null) AddRecord(state, state.Settings.Members, new Member { Id = SetupPartnerId, Name = partner });
            else { p.Deleted = false; p.Name = partner; Touch(state, p); }
        }
        else if (p is not null && !p.Deleted && state.Settings.CurrentMemberId != SetupPartnerId) SoftDelete(state, p);
        MarkSetupStep(state, SetupSteps.Household);
    }

    /// <summary>Create-or-update a monthly Tx rule with a fixed id (validated by the caller). A new day, or reviving a deleted/inactive
    /// rule, reschedules from today; otherwise NextDate is kept (posted occurrences use ids rec_&lt;id&gt;_&lt;date&gt;, so nothing duplicates).</summary>
    private Recurring UpsertSetupRecurring(WafraState state, string id, TxType type, string catId, decimal amount, int day,
        string? walletId, string note, int? remaining, string? loanId, DateOnly t0,
        RecurrenceFreq freq = RecurrenceFreq.Monthly, bool variable = false, string? memberId = null)
    {
        var r = FindAny(state.Recurring, id);
        if (r is null)
            return AddRecurringCore(state, new RecurringInput
            {
                Id = id, Type = type, CatId = catId, Amount = amount, Freq = freq, Day = day, StartDate = t0,
                WalletId = walletId, Note = note, RemainingCount = remaining, LoanId = loanId, Variable = variable, MemberId = memberId,
            }, t0);
        var restart = r.Deleted || !r.Active || r.Freq != freq || r.Day != day || r.Kind != RecurringKind.Tx;
        var anchor = freq == RecurrenceFreq.Biweekly ? (!restart && r.Anchor is not null ? r.Anchor : FirstOccurrence(RecurrenceFreq.Weekly, day, t0)) : null;
        r.Deleted = false; r.Kind = RecurringKind.Tx; r.Type = type; r.CatId = catId; r.GoalId = null;
        r.Amount = Amount(state, amount); r.Freq = freq; r.Day = day; r.Anchor = anchor; r.Variable = variable;
        r.WalletId = WalletOrDefault(state, walletId);
        r.Note = note; r.RemainingCount = remaining; r.LoanId = loanId; r.PausedReason = null; r.Active = remaining != 0;
        if (memberId is not null) r.MemberId = MemberOrDefault(state, memberId);
        if (Find(state.Settings.Members, r.MemberId) is null) r.MemberId = state.Settings.CurrentMemberId;
        if (restart)
        {
            r.NextDate = FirstOccurrence(freq, day, t0, anchor);
            if (r.StartsOn is null || r.StartsOn > t0) r.StartsOn = r.NextDate; // not started yet → starts on the new schedule
        }
        Touch(state, r);
        return r;
    }

    private static readonly Dictionary<string, string> IncomeCategoryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["salary"] = "cat_salary", ["freelance"] = "cat_freelance", ["rental"] = "cat_rental", ["rent"] = "cat_rental",
        ["business"] = "cat_business", ["allowance"] = "cat_allowance", ["side"] = "cat_side", ["gift"] = "cat_gift",
        ["other"] = "cat_other_income", ["other_income"] = "cat_other_income",
    };

    internal const string SetupIncomePrefix = "rec_setup_income_";

    private static bool IsSetupIncomeId(string id) => id == SetupSalaryId || id.StartsWith(SetupIncomePrefix, StringComparison.Ordinal);

    /// <summary>
    /// Step 4 (multi-income). Each row with Amount &gt; 0 becomes an income source (Recurring, Type Income): the FIRST salary row keeps
    /// id rec_setup_salary (back-compat), every other row is rec_setup_income_&lt;n&gt; (n = its 1-based position among the other rows).
    /// Frequency monthly (Day 1–31) | weekly / biweekly (Day = weekday 0–6; biweekly anchors on the first such weekday ≥ today and
    /// keeps that anchor on re-runs). Variable rows are never auto-posted (Amount = expected per month). Re-running updates in place;
    /// setup income sources missing from the list (or Amount ≤ 0) are removed. Income sources never count toward the free recurring
    /// limit. Validates everything first (err_category, err_amount, err_recurring, err_wallet, err_member). Marks step "income".
    /// </summary>
    public List<Recurring> ApplySetupIncomes(WafraState state, IReadOnlyList<SetupIncome> incomes, DateOnly? today = null)
    {
        var t0 = today ?? Today;
        incomes ??= Array.Empty<SetupIncome>();
        var rows = new List<(string Id, SetupIncome Row, string CatId)>();
        var salaryTaken = false; var n = 0;
        foreach (var x in incomes)
        {
            if (x is null || string.IsNullOrWhiteSpace(x.CatKey)) throw Fail(ErrorCodes.Category);
            var key = x.CatKey.Trim();
            var catId = IncomeCategoryKeys.TryGetValue(key, out var cid) ? cid : key.StartsWith("cat_", StringComparison.Ordinal) ? key : "cat_" + key;
            string id;
            if (catId == "cat_salary" && !salaryTaken) { salaryTaken = true; id = SetupSalaryId; }
            else id = SetupIncomePrefix + ++n;
            if (x.Amount <= 0) continue;
            CheckTypeCat(state, TxType.Income, catId);
            Amount(state, x.Amount); CheckRecurringShape(x.Frequency, x.Day); WalletOrDefault(state, x.WalletId);
            if (x.MemberId is not null) MemberOrDefault(state, x.MemberId);
            rows.Add((id, x, catId));
        }
        var keep = rows.Select(r => r.Id).ToHashSet();
        foreach (var r in Live(state.Recurring).Where(r => IsSetupIncomeId(r.Id) && !keep.Contains(r.Id)).ToList()) SoftDelete(state, r);
        var result = new List<Recurring>();
        foreach (var (id, x, catId) in rows)
            result.Add(UpsertSetupRecurring(state, id, TxType.Income, catId, x.Amount, x.Day, x.WalletId, CleanText(x.Name), null, null, t0,
                x.Frequency, x.Variable, x.MemberId));
        MarkSetupStep(state, SetupSteps.Income);
        return result;
    }

    // ================================================================ notification plan
    private sealed record PlanRow(string Key, DateTime FireAt, string Kind, string TitleKey, string BodyKey, Dictionary<string, object?> Params, string DeepLink);

    /// <summary>Moves a time inside quiet hours [QuietStart, QuietEnd) (may wrap midnight) to the next QuietEnd.</summary>
    public static DateTime ApplyQuietHours(DateTime fire, TimeOnly quietStart, TimeOnly quietEnd)
    {
        if (quietStart == quietEnd) return fire;
        var t = TimeOnly.FromDateTime(fire);
        var inside = quietStart < quietEnd ? t >= quietStart && t < quietEnd : t >= quietStart || t < quietEnd;
        if (!inside) return fire;
        var d = DateOnly.FromDateTime(fire);
        if (quietStart > quietEnd && t >= quietStart) d = d.AddDays(1);
        return d.ToDateTime(quietEnd);
    }

    /// <summary>Stable non-negative int id for a notification key (FNV-1a over UTF-16, &amp; 0x7FFFFFFF).</summary>
    public static int NotificationId(string key) => (int)(Fnv1a(key) & 0x7FFFFFFF);

    /// <summary>
    /// Deterministic on-device reminder plan for (now, now + days], local wall-clock time = now.DateTime (now's own offset; tx
    /// timestamps are converted with now.Offset, no machine time zone involved). Hosts cancel everything and schedule the result on
    /// every save/resume. Empty when Settings.Notifications.Enabled is false. Per enabled type:
    /// <list type="bullet">
    /// <item>bill: each upcoming occurrence of an active recurring expense (loan installments included, RemainingCount respected):
    ///   the day before and the day itself at ReminderTime. Key bill:&lt;recurringId&gt;:&lt;date&gt;:before|due.</item>
    /// <item>debt: open debts with a due date and something outstanding: the day before and the day at ReminderTime; when overdue,
    ///   every 7 days after the due date. Key debt:&lt;id&gt;:&lt;date&gt;:before|due|overdue.</item>
    /// <item>budget: this month, once per category and level: ≥ 90% (near; daily-kind only) and &gt; 100% (over), at the first
    ///   ReminderTime after the transaction that crossed it (already-passed ones are not repeated). Key budget:&lt;catId&gt;:&lt;yyyy-MM&gt;:near|over.</item>
    /// <item>goal: goals currently behind, weekly (on the weekday of the goal's start) at ReminderTime until the deadline.
    ///   Key goal:&lt;id&gt;:&lt;date&gt;.</item>
    /// <item>entry (DailyNudge toggle): each enabled EntryReminder on its Days at its Time (first MaxEntryReminders). Skipped when a
    ///   manual tx was created in the EntrySkipWindow before it, or, for the day's last reminder, when any manual tx is dated that day.
    ///   Key entry:&lt;reminderId&gt;:&lt;date&gt;; deep link wafra://add.</item>
    /// </list>
    /// Quiet hours move items to QuietEnd. Sorted by FireAt then Key (ordinal), capped at max.
    /// </summary>
    public NotificationPlan NotificationPlan(WafraState state, DateTimeOffset now, int days = 14, int max = 60)
    {
        var n = state.Settings?.Notifications;
        if (n is null || !n.Enabled || days <= 0 || max <= 0) return new NotificationPlan(Array.Empty<NotificationItem>());
        var start = now.DateTime; var end = start.AddDays(days);
        var today = DateOnly.FromDateTime(start); var lastDay = DateOnly.FromDateTime(end);
        var c = Cur(state); var lang = string.IsNullOrEmpty(state.Settings!.Lang) ? "ar" : state.Settings.Lang;
        var rt = n.ReminderTime;
        var rows = new List<PlanRow>();
        void Add(string key, DateTime fire, string kind, string title, string body, Dictionary<string, object?> p, string link)
        {
            var f = ApplyQuietHours(fire, n.QuietStart, n.QuietEnd);
            if (f > start && f <= end) rows.Add(new PlanRow(key, f, kind, title, body, p, link));
        }
        DateTime At(DateOnly d, TimeOnly t) => d.ToDateTime(t);
        DateTime? Moment(string? stamp, DateTimeOffset updated)
        {
            if (!string.IsNullOrEmpty(stamp) && DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                return dto.ToOffset(now.Offset).DateTime;
            return updated > DateTimeOffset.MinValue ? updated.ToOffset(now.Offset).DateTime : null;
        }

        if (n.Bills)
            foreach (var r in Live(state.Recurring).Where(r => r.Active && r.Kind == RecurringKind.Tx && r.Type == TxType.Expense && r.NextDate != default))
            {
                var catName = CategoryName(state, r.CatId, lang);
                var link = r.LoanId is not null ? "wafra://loans/" + r.LoanId : "wafra://recurring/" + r.Id;
                foreach (var d in PendingOccurrences(state, r).TakeWhile(x => x <= lastDay.AddDays(1)))
                {
                    if (d < today) continue;
                    Dictionary<string, object?> P(int dd) => new()
                    {
                        ["name"] = string.IsNullOrEmpty(r.Note) ? catName : r.Note, ["catName"] = catName, ["amount"] = r.Amount,
                        ["currency"] = c, ["date"] = d, ["days"] = dd, ["recurringId"] = r.Id, ["loanId"] = r.LoanId,
                    };
                    var k = "bill:" + r.Id + ":" + d.ToIso();
                    Add(k + ":before", At(d.AddDays(-1), rt), "bill", NotificationKeys.BillTomorrowTitle, NotificationKeys.BillTomorrowBody, P(1), link);
                    Add(k + ":due", At(d, rt), "bill", NotificationKeys.BillTodayTitle, NotificationKeys.BillTodayBody, P(0), link);
                }
            }

        if (n.Debts)
            foreach (var d in OpenDebts(state))
            {
                if (d.DueDate is not DateOnly due) continue;
                var left = DebtOutstanding(state, d.Id);
                if (left <= 0) continue;
                var dir = d.Direction == DebtDirection.Lent ? "lent" : "borrowed";
                var link = "wafra://debts/" + d.Id;
                Dictionary<string, object?> P(DateOnly on) => new()
                {
                    ["person"] = d.Person, ["amount"] = left, ["currency"] = c, ["date"] = due, ["days"] = IsoDate.DaysBetween(on, due),
                    ["debtId"] = d.Id, ["direction"] = dir,
                };
                var dueT = "notif_debt_" + dir + "_due_title"; var dueB = "notif_debt_" + dir + "_due_body";
                Add("debt:" + d.Id + ":" + due.ToIso() + ":before", At(due.AddDays(-1), rt), "debt", dueT, dueB, P(due.AddDays(-1)), link);
                Add("debt:" + d.Id + ":" + due.ToIso() + ":due", At(due, rt), "debt", dueT, dueB, P(due), link);
                var first = due.AddDays(7);
                if (first < today) first = due.AddDays((IsoDate.DaysBetween(due, today) + 6) / 7 * 7);
                for (var o = first; o <= lastDay; o = o.AddDays(7))
                    Add("debt:" + d.Id + ":" + o.ToIso() + ":overdue", At(o, rt), "debt",
                        "notif_debt_" + dir + "_overdue_title", "notif_debt_" + dir + "_overdue_body", P(o), link);
            }

        if (n.Budget)
        {
            var (from, to) = IsoDate.MonthRange(today);
            var summary = MonthSummary(state, today).ByCategory.ToDictionary(b => b.CatId);
            foreach (var cat in Live(state.Categories).Where(x => x.Type == TxType.Expense && !x.Archived && x.Budget > 0))
            {
                var budget = Money.ToMinor(cat.Budget, c);
                long cum = 0; DateTime? near = null, over = null;
                var txs = Live(state.Tx).Where(t => t.Type == TxType.Expense && t.CatId == cat.Id && t.Date >= from && t.Date <= to)
                    .Select(t =>
                    {
                        var dayStart = t.Date.ToDateTime(TimeOnly.MinValue);
                        var m = Moment(t.Created, t.UpdatedAt) ?? t.Date.ToDateTime(new TimeOnly(12, 0));
                        return (Tx: t, At: m < dayStart ? dayStart : m);
                    })
                    .OrderBy(x => x.At).ThenBy(x => x.Tx.Id, StringComparer.Ordinal);
                foreach (var (t, at) in txs)
                {
                    cum += Money.ToMinor(t.Amount, c);
                    if (near is null && cum * 10 >= budget * 9) near = at;
                    if (over is null && cum > budget) { over = at; break; }
                }
                DateTime NextRt(DateTime m) { var cand = At(DateOnly.FromDateTime(m), rt); return cand > m ? cand : cand.AddDays(1); }
                summary.TryGetValue(cat.Id, out var s);
                var p = new Dictionary<string, object?>
                {
                    ["catId"] = cat.Id, ["name"] = CategoryName(state, cat.Id, lang), ["pct"] = s?.Pct, ["spent"] = s?.Spent ?? 0m,
                    ["budget"] = cat.Budget, ["currency"] = c,
                };
                var month = from.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var link = "wafra://budget/" + cat.Id;
                var overFire = over is DateTime ov ? NextRt(ov) : (DateTime?)null;
                if (overFire is DateTime of)
                    Add("budget:" + cat.Id + ":" + month + ":over", of, "budget", NotificationKeys.BudgetOverTitle, NotificationKeys.BudgetOverBody, p, link);
                if (near is DateTime nr && cat.Kind != CategoryKind.Monthly && NextRt(nr) != overFire)
                    Add("budget:" + cat.Id + ":" + month + ":near", NextRt(nr), "budget", NotificationKeys.BudgetNearTitle, NotificationKeys.BudgetNearBody, p, link);
            }
        }

        if (n.Goals)
            foreach (var g in ActiveGoals(state))
            {
                var gp = GoalProgress(state, g.Id, today);
                if (gp.Status != GoalStatus.Behind) continue;
                var anchor = (string.IsNullOrEmpty(g.Created) ? null : Moment(g.Created, default) is DateTime gm ? DateOnly.FromDateTime(gm) : (DateOnly?)null)
                    ?? g.Deadline ?? new DateOnly(2000, 1, 2);
                var off = ((IsoDate.DaysBetween(anchor, today) % 7) + 7) % 7;
                var p = new Dictionary<string, object?>
                {
                    ["goalId"] = g.Id, ["name"] = g.Name, ["saved"] = gp.Saved, ["target"] = gp.Target, ["expectedByNow"] = gp.ExpectedByNow, ["currency"] = c,
                };
                for (var d = off == 0 ? today : today.AddDays(7 - off); d <= lastDay && (g.Deadline is null || d <= g.Deadline); d = d.AddDays(7))
                    Add("goal:" + g.Id + ":" + d.ToIso(), At(d, rt), "goal", NotificationKeys.GoalBehindTitle, NotificationKeys.GoalBehindBody, p, "wafra://goals/" + g.Id);
            }

        if (n.Income)
            foreach (var r in IncomeSources(state).Where(r => r.Active && r.Variable))
                foreach (var d in Occurrences(r, r.StartsOn is DateOnly so && so > today ? so : today, lastDay))
                {
                    if (VariableIncomeReceived(state, r, d)) continue;
                    Add("income:" + r.Id + ":" + d.ToIso(), At(d, rt), "income", NotificationKeys.IncomeCheckTitle, NotificationKeys.IncomeCheckBody,
                        new() { ["name"] = SourceName(state, r), ["amount"] = r.Amount, ["currency"] = c, ["date"] = d, ["occurrence"] = d.ToIso(), ["recurringId"] = r.Id, ["memberId"] = r.MemberId },
                        IncomeCheckLink(r.Id, d));
                }

        if (n.DailyNudge)
        {
            var reminders = (n.EntryReminders ?? new() { EntryReminderPresets.Evening.ToReminder() })
                .Where(r => r is not null).Take(MaxEntryReminders).Where(r => r.Enabled && r.Days is { Count: > 0 }).ToList();
            var manual = Live(state.Tx).Where(t => t.RecurringId is null).ToList();
            var moments = manual.Select(t => Moment(t.Created, t.UpdatedAt)).OfType<DateTime>().ToList();
            var datedDays = manual.Select(t => t.Date).ToHashSet();
            for (var d = today; d <= lastDay; d = d.AddDays(1))
            {
                var todays = reminders.Where(r => r.Days.Contains(d.DayOfWeek))
                    .OrderBy(r => r.Time).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
                if (todays.Count == 0) continue;
                var last = todays[^1];
                foreach (var r in todays)
                {
                    var fire = At(d, r.Time);
                    if (moments.Any(m => m < fire && m >= fire - EntrySkipWindow)) continue;
                    if (ReferenceEquals(r, last) && datedDays.Contains(d)) continue;
                    var label = r.Label ?? EntryReminderPresets.All.FirstOrDefault(x => x.Id == r.Id)?.LabelKey;
                    Add("entry:" + r.Id + ":" + d.ToIso(), fire, "entry", NotificationKeys.EntryTitle, NotificationKeys.EntryBody,
                        new() { ["reminderId"] = r.Id, ["label"] = label, ["time"] = r.Time.ToString("HH:mm", CultureInfo.InvariantCulture) },
                        "wafra://add");
                }
            }
        }

        var used = new HashSet<int>();
        var items = new List<NotificationItem>();
        foreach (var r in rows.OrderBy(r => r.FireAt).ThenBy(r => r.Key, StringComparer.Ordinal).Take(max))
        {
            var id = NotificationId(r.Key);
            for (var k = 1; !used.Add(id); k++) id = NotificationId(r.Key + "#" + k);
            items.Add(new NotificationItem(id, r.Key, r.FireAt, r.TitleKey, r.BodyKey, r.Params, r.DeepLink, r.Kind));
        }
        return new NotificationPlan(items);
    }
}
