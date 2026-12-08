using System.Text.Json.Nodes;
using Wafra.Core;

namespace Wafra.Core.Tests;

public sealed class IncomeTests : TestBase
{
    private static readonly string[] IncomeCats = { "cat_salary", "cat_side", "cat_gift", "cat_freelance", "cat_rental", "cat_business", "cat_allowance", "cat_other_income" };

    [Fact]
    public void IncomeCategoriesAndIdempotentMigration()
    {
        var s = Fresh("ar");
        Assert.Equal(IncomeCats.OrderBy(x => x), s.Categories.Where(c => c.Type == TxType.Income).Select(c => c.Id).OrderBy(x => x));
        Assert.Equal("عمل حر", WafraService.CategoryName(s, "cat_freelance", "ar"));
        Assert.Equal("Rental income", WafraService.CategoryName(s, "cat_rental", "en"));

        var node = JsonNode.Parse(Snap(s))!;
        var cats = node["categories"]!.AsArray();
        foreach (var c in cats.Where(c => (string)c!["id"]! is "cat_freelance" or "cat_business").ToList()) cats.Remove(c);
        var old = WafraJson.DeserializeState(node.ToJsonString());
        Assert.Equal(20, old.Categories.Count);
        WafraService.Migrate(old);
        Assert.Equal(22, old.Categories.Count);
        WafraService.Migrate(old);
        Assert.Equal(22, old.Categories.Count);
        Assert.Equal(22, old.Categories.Select(c => c.Id).Distinct().Count());
    }

    private Recurring Income(WafraState s, decimal amount, RecurrenceFreq freq, int? day = null, DateOnly? anchor = null, bool variable = false,
        string cat = "cat_salary", string? note = null, DateOnly? start = null) =>
        Core.AddRecurring(s, new RecurringInput
        {
            Type = TxType.Income, CatId = cat, Amount = amount, Freq = freq, Day = day, Anchor = anchor, Variable = variable, Note = note,
            StartDate = start ?? D("2026-11-01"), WalletId = "w_bank",
        }, start ?? D("2026-11-01"));

    [Fact]
    public void BiweeklyAndWeeklyPostWithCatchUp()
    {
        var s = Fresh();
        var bw = Income(s, 300, RecurrenceFreq.Biweekly, anchor: D("2026-11-06")); // Friday
        Assert.Equal((5, D("2026-11-06"), D("2026-11-06")), (bw.Day, bw.Anchor!.Value, bw.NextDate));
        var wk = Income(s, 50, RecurrenceFreq.Weekly, day: 0, cat: "cat_side", start: D("2026-11-25")); // Sundays
        Assert.Equal(D("2026-11-29"), wk.NextDate);
        Core.PostDueRecurring(s, T);
        Assert.Equal(new[] { "2026-11-06", "2026-11-20", "2026-12-04" }, s.Tx.Where(t => t.RecurringId == bw.Id).Select(t => t.Date.ToIso()));
        Assert.Equal(new[] { "2026-11-29", "2026-12-06" }, s.Tx.Where(t => t.RecurringId == wk.Id).Select(t => t.Date.ToIso()));
        Assert.Equal((D("2026-12-18"), D("2026-12-13")), (bw.NextDate, wk.NextDate));
        Assert.Empty(Core.PostDueRecurring(s, T)); // idempotent

        Throws(ErrorCodes.Recurring, () => Income(s, 1, RecurrenceFreq.Biweekly, day: 2, anchor: D("2026-11-06")));
        Throws(ErrorCodes.Recurring, () => Core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, CatId = "cat_rent", Amount = 1, Freq = RecurrenceFreq.Monthly, Variable = true }));
        Assert.Equal(D("2026-11-20"), WafraService.FirstOccurrence(RecurrenceFreq.Biweekly, 5, D("2026-11-07"), D("2026-12-04")));

        // round-trips and validates in backups
        var back = WafraService.Migrate(WafraJson.DeserializeState(Snap(s)));
        Assert.Equal(Snap(s), Snap(back));
        Assert.Contains("\"freq\": \"biweekly\"", Snap(s));
        var node = JsonNode.Parse(Core.ExportJson(s))!;
        node["state"]!["recurring"]![0]!.AsObject().Remove("anchor");
        Assert.Equal(ErrorCodes.Backup, Assert.Throws<DomainException>(() => Core.ImportJson(Fresh(), node.ToJsonString())).Code);
    }

    [Fact]
    public void VariableIncomeIsNotPostedButAsked()
    {
        var s = Fresh();
        var fl = Income(s, 400, RecurrenceFreq.Monthly, day: 5, variable: true, cat: "cat_freelance", note: "Design work");
        Core.PostDueRecurring(s, T);
        Assert.Empty(s.Tx);
        Assert.Equal(D("2027-01-05"), fl.NextDate);

        var due = Assert.Single(WafraService.VariableIncomeDue(s, T));
        Assert.Equal(D("2026-12-05"), due.Occurrence);
        var item = Core.TodayBriefing(s, T, "en").Single(b => b.Kind == BriefingKind.Income);
        Assert.Equal(("brief_income_check", "income", "Design work", 400m, "wafra://income/" + fl.Id + "?occurrence=2026-12-05"),
            (item.TitleKey, item.KindKey, item.Params["name"], item.Params["amount"], item.Params["deepLink"]));

        var tx = Core.LogVariableIncome(s, fl.Id, 350.5m, D("2026-12-07"));
        Assert.Equal((TxType.Income, "cat_freelance", fl.Id, "manual", "w_bank"), (tx.Type, tx.CatId, tx.RecurringId, tx.Source, tx.WalletId));
        Assert.Empty(WafraService.VariableIncomeDue(s, T));
        Assert.DoesNotContain(Core.TodayBriefing(s, T), b => b.Kind == BriefingKind.Income);
        Throws(ErrorCodes.Recurring, () => Core.LogVariableIncome(s, Income(s, 1, RecurrenceFreq.Monthly, day: 1).Id, 1));
    }

    [Fact]
    public void VariableIncomeNotificationsRespectQuietHours()
    {
        var s = Fresh();
        var n = s.Settings.Notifications!;
        n.Bills = n.Debts = n.Budget = n.Goals = n.DailyNudge = false;
        var fl = Income(s, 400, RecurrenceFreq.Monthly, day: 10, variable: true, cat: "cat_freelance");
        var p = Core.NotificationPlan(s, new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.FromHours(3)), days: 40).Items;
        Assert.Equal(new[] { "income:" + fl.Id + ":2026-12-10", "income:" + fl.Id + ":2027-01-10" }, p.Select(x => x.Key));
        Assert.Equal(("income", "notif_income_check_title", "notif_income_check_body", "wafra://income/" + fl.Id + "?occurrence=2026-12-10", new DateTime(2026, 12, 10, 9, 0, 0)),
            (p[0].Kind, p[0].TitleKey, p[0].BodyKey, p[0].DeepLink, p[0].FireAt));

        n.ReminderTime = new TimeOnly(23, 0); // inside quiet hours → 07:30 next day
        p = Core.NotificationPlan(s, new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.FromHours(3)), days: 14).Items;
        Assert.Equal(new DateTime(2026, 12, 11, 7, 30, 0), Assert.Single(p).FireAt);

        Core.LogVariableIncome(s, fl.Id, D("2026-12-10"), 100, D("2026-12-08")); // December's occurrence confirmed early → its check dropped
        Assert.Empty(Core.NotificationPlan(s, new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.FromHours(3)), days: 14).Items);
        n.Income = false;
        Assert.Empty(Core.NotificationPlan(s, new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.FromHours(3)), days: 60).Items);
        Assert.Contains("notif_income_check_title", NotificationKeys.All);
        Assert.Contains("brief_income_check", BriefingKeys.All);
    }

    [Fact]
    public void SetupIncomesStableIdsAndFreeHousehold()
    {
        var s = Fresh();
        var sara = Core.AddMember(s, "Sara");
        var rows = new[]
        {
            new SetupIncome("Omar salary", "salary", 650, 25, WalletId: "w_bank"),
            new SetupIncome("Sara salary", "salary", 480, 1, MemberId: sara.Id),
            new SetupIncome("Freelance", "freelance", 300, 15, Variable: true),
        };
        var res = Core.ApplySetupIncomes(s, rows);
        Assert.Equal(new[] { "rec_setup_salary", "rec_setup_income_1", "rec_setup_income_2" }, res.Select(r => r.Id));
        Assert.Equal((sara.Id, true), (res[1].MemberId, res[2].Variable));
        Core.ApplySetupBills(s, new[] { new SetupBill("rent", 250, 1), new SetupBill("loan", 180, 5, Months: 24), new SetupBill("internet", 25, 10),
            new SetupBill("phone", 10, 12), new SetupBill("subs", 7, 20), new SetupBill("bills", 30, 15) });
        Assert.False(Core.HasPro(s));
        Assert.Equal((9, 6), (WafraService.ActiveRecurring(s).Count(), WafraService.LimitedRecurringCount(s)));
        Throws(ErrorCodes.ProRequired, () => Core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, CatId = "cat_bills", Amount = 1, Freq = RecurrenceFreq.Monthly }));
        Assert.NotNull(Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_rental", Amount = 200, Freq = RecurrenceFreq.Monthly }));

        // re-run: update in place, drop the freelance row, weekly/biweekly rows
        var again = Core.ApplySetupIncomes(s, new[]
        {
            new SetupIncome("Omar salary", "salary", 700, 25, WalletId: "w_bank"),
            new SetupIncome("Sara salary", "salary", 480, 4, RecurrenceFreq.Biweekly, MemberId: sara.Id),
        });
        Assert.Equal(new[] { "rec_setup_salary", "rec_setup_income_1" }, again.Select(r => r.Id));
        Assert.Equal(700m, again[0].Amount);
        Assert.Equal((RecurrenceFreq.Biweekly, D("2026-12-10"), D("2026-12-10")), (again[1].Freq, again[1].Anchor!.Value, again[1].NextDate));
        Assert.Null(WafraService.Find(s.Recurring, "rec_setup_income_2"));
        var anchor = again[1].Anchor;
        Clock.Today = T.AddDays(3);
        Assert.Equal(anchor, Core.ApplySetupIncomes(s, new[] { new SetupIncome("Omar salary", "salary", 700, 25), new SetupIncome("Sara salary", "salary", 500, 4, RecurrenceFreq.Biweekly, MemberId: sara.Id) })[1].Anchor);

        // the old single-salary wrapper keeps the other sources
        Core.ApplySetupIncome(s, 720, 25);
        Assert.NotNull(WafraService.Find(s.Recurring, "rec_setup_income_1"));
        Assert.Equal(720m, WafraService.Find(s.Recurring, "rec_setup_salary")!.Amount);
        Throws(ErrorCodes.Category, () => Core.ApplySetupIncomes(s, new[] { new SetupIncome("x", "rent_expense", 1, 1) }));
        Throws(ErrorCodes.Category, () => Core.ApplySetupIncomes(s, new[] { new SetupIncome("x", "cat_rent", 1, 1) }));
        Throws(ErrorCodes.Recurring, () => Core.ApplySetupIncomes(s, new[] { new SetupIncome("x", "salary", 1, 9, RecurrenceFreq.Weekly) }));
        Throws(ErrorCodes.Member, () => Core.ApplySetupIncomes(s, new[] { new SetupIncome("x", "salary", 1, 1, MemberId: "nope") }));
    }

    [Fact]
    public void IncomeBySourceAndExpectedIncome()
    {
        var s = Fresh();
        var bw = Income(s, 300, RecurrenceFreq.Biweekly, anchor: D("2026-11-06"), note: "Shop wages");
        var fl = Income(s, 400, RecurrenceFreq.Monthly, day: 5, variable: true, cat: "cat_freelance");
        var wk = Income(s, 20, RecurrenceFreq.Weekly, day: 0, cat: "cat_side"); // Sundays: Dec 6, 13, 20, 27
        Core.PostDueRecurring(s, T);
        Core.LogVariableIncome(s, fl.Id, 250, D("2026-12-06"));
        Inc(s, "cat_gift", 40, "2026-12-03");

        var rows = WafraService.IncomeBySource(s, T);
        Assert.Equal(new[] { (bw.Id, 600m, 300m, 2), (fl.Id, 400m, 250m, 1), (wk.Id, 80m, 20m, 4), ((string?)null, 0m, 40m, 0) },
            rows.Select(r => (r.RecurringId, r.Expected, r.Received, r.Occurrences)));
        Assert.Equal(("Shop wages", RecurrenceFreq.Biweekly), (rows[0].Name, rows[0].Freq!.Value));
        Assert.Equal("cat_gift", rows[3].CatId);
        Assert.Equal(1080m, WafraService.ExpectedMonthlyIncome(s, T));
        Assert.Equal(rows, WafraService.MonthSummary(s, T).IncomeBySource);
        Assert.Equal(WafraService.MonthSummary(s, T).Income, rows.Sum(r => r.Received));

        Core.UpdateRecurring(s, wk.Id, new RecurringPatch { Active = false });
        Assert.DoesNotContain(WafraService.IncomeBySource(s, T), r => r.RecurringId == wk.Id && r.Expected > 0);
    }

    [Fact]
    public void CheckInsAreNotReportedAsAutoPosted()
    {
        var s = Fresh();
        var fl = Income(s, 400, RecurrenceFreq.Monthly, day: 5, variable: true, cat: "cat_freelance", note: "Design work");
        var salary = Income(s, 500, RecurrenceFreq.Monthly, day: 8, start: T);
        Core.LogVariableIncome(s, fl.Id, 300, T);
        Assert.Equal(TxSources.Manual, s.Tx.Single(t => t.RecurringId == fl.Id).Source);
        Assert.DoesNotContain(Core.TodayBriefing(s, T), b => b.TitleKey == BriefingKeys.Posted);

        Core.PostDueRecurring(s, T); // a real auto-post today still shows, alone
        var posted = Core.TodayBriefing(s, T, "en").Single(b => b.TitleKey == BriefingKeys.Posted);
        Assert.Equal(new[] { "Salary" }, (List<string>)posted.Params["names"]!);
        Assert.Equal(salary.Id, s.Tx.Single(t => t.Source == TxSources.Recurring).RecurringId);
    }

    [Fact]
    public void OccurrencesBeforeTheStartAreNotExpected()
    {
        // CEO demo: salary payday 1 set up on Dec 9 → December expects nothing, January expects 650
        Clock.Today = D("2026-12-09");
        var s = Fresh();
        var sal = Core.ApplySetupIncome(s, 650, 1, "w_bank")!;
        Assert.Equal(D("2027-01-01"), sal.StartsOn);
        var dec = Assert.Single(WafraService.IncomeBySource(s, D("2026-12-09")));
        Assert.Equal((0m, 0m, 0, (DateOnly?)D("2027-01-01")), (dec.Expected, dec.Received, dec.Occurrences, dec.StartsOn));
        Assert.Equal(0m, WafraService.ExpectedMonthlyIncome(s, D("2026-12-09")));
        var jan = Assert.Single(WafraService.IncomeBySource(s, D("2027-01-15")));
        Assert.Equal((650m, 1, (DateOnly?)null), (jan.Expected, jan.Occurrences, jan.StartsOn));

        // still not started → a new payday moves the start
        Core.ApplySetupIncome(s, 650, 25, "w_bank");
        Assert.Equal(D("2026-12-25"), sal.StartsOn);
        Assert.Equal(650m, WafraService.ExpectedMonthlyIncome(s, D("2026-12-09")));

        // biweekly from mid-month counts only its own occurrences; a variable source created after its day is not "due" yet
        var bw = Income(s, 300, RecurrenceFreq.Biweekly, anchor: D("2026-12-18"), start: D("2026-12-09"));
        Assert.Equal((300m, 1), WafraService.IncomeBySource(s, D("2026-12-09")).Where(r => r.RecurringId == bw.Id).Select(r => (r.Expected, r.Occurrences)).Single());
        var fl = Income(s, 400, RecurrenceFreq.Monthly, day: 5, variable: true, cat: "cat_freelance", start: D("2026-12-09"));
        Assert.Equal(D("2027-01-05"), fl.StartsOn);
        Assert.Empty(WafraService.VariableIncomeDue(s, D("2026-12-09")));
        Assert.Equal(0m, WafraService.IncomeBySource(s, D("2026-12-09")).Single(r => r.RecurringId == fl.Id).Expected);
        Assert.Single(WafraService.VariableIncomeDue(s, D("2027-01-06")));

        // legacy rules (no StartsOn) keep counting the whole month; round-trip keeps the field
        var back = WafraService.Migrate(WafraJson.DeserializeState(Snap(s)));
        Assert.Equal(D("2026-12-25"), back.Recurring.Single(r => r.Id == sal.Id).StartsOn);
        sal.StartsOn = null;
        Assert.Null(WafraService.IncomeBySource(s, D("2026-12-09")).Single(r => r.RecurringId == sal.Id).StartsOn);
    }

    // ================================================================ safe to spend (CEO day-one scenario)
    private WafraState DayOne()
    {
        var s = Fresh();
        Core.ApplySetupWallets(s, new[] { new SetupWallet(WalletKind.Cash, null, 120), new SetupWallet(WalletKind.Bank, null, 1450) });
        Core.ApplySetupIncome(s, 650, 1, "w_bank");
        Core.ApplySetupBills(s, new[] { new SetupBill("rent", 250, 1, "w_bank") });
        Core.PostDueRecurring(s, T);
        return s;
    }

    [Fact]
    public void SafeToSpendOnDayOneUsesBalancesUntilPayday()
    {
        var s = DayOne();
        var info = WafraService.SafeToSpend(s, T);
        // rent is due Jan 1 = payday → not subtracted (bills due ON the payday are paid from that income)
        Assert.Equal((65.416m, "cashflow", D("2027-01-01"), 24, 1570m, 0m, 0m),
            (info.Amount, info.Basis, info.NextIncome!.Value, info.Days, info.Spendable, info.UpcomingBills, info.UpcomingGoals));
        Assert.Equal(65.416m, WafraService.SafeToSpendToday(s, T));
        var safe = Core.TodayBriefing(s, T).Single(b => b.Kind == BriefingKind.Safe);
        Assert.Equal((65.416m, "cashflow", (object?)D("2027-01-01"), (object?)24), ((decimal)safe.Params["amount"]!, safe.Params["basis"], safe.Params["until"], safe.Params["days"]));

        // a bill due before payday and a goal deposit due before payday are reserved
        Core.ApplySetupBills(s, new[] { new SetupBill("rent", 250, 1, "w_bank"), new SetupBill("internet", 25, 10) });
        Core.AddGoal(s, new GoalInput { Name = "Laptop", Target = 600, AutoMonthly = 50, AutoDay = 20, WalletId = "w_bank" });
        info = WafraService.SafeToSpend(s, T);
        Assert.Equal((25m, 50m), (info.UpcomingBills, info.UpcomingGoals));
        Assert.Equal(Math.Floor((1570m - 75m) / 24 * 1000) / 1000, info.Amount);

        // spending lowers it the same day
        Exp(s, "cat_food", 100, "2026-12-08", "w_cash");
        Assert.Equal(Math.Floor((1470m - 75m) / 24 * 1000) / 1000, WafraService.SafeToSpendToday(s, T));

        // a budget is never overridden: the lower of cashflow and the month budget formula wins
        Core.SetBudget(s, "cat_food", 300); // (300 − 100) / 24 days left in Dec = 8.333
        info = WafraService.SafeToSpend(s, T);
        Assert.Equal((8.333m, "budget"), (info.Amount, info.Basis));
    }

    [Fact]
    public void SafeToSpendFallsBackWithoutFixedIncome()
    {
        var s = Fresh();
        Core.ApplySetupWallets(s, new[] { new SetupWallet(WalletKind.Cash, null, 120) });
        Inc(s, "cat_gift", 240, "2026-12-01");
        Assert.Equal((10m, "month"), (WafraService.SafeToSpend(s, T).Amount, WafraService.SafeToSpend(s, T).Basis)); // 240 / 24
        Income(s, 400, RecurrenceFreq.Monthly, day: 20, variable: true, cat: "cat_freelance"); // variable income is not "next income"
        Assert.Equal("month", WafraService.SafeToSpend(s, T).Basis);

        // biweekly payday is the nearest income: Fri Dec 11 → 3 days
        Income(s, 300, RecurrenceFreq.Biweekly, anchor: D("2026-12-11"), start: T);
        var info = WafraService.SafeToSpend(s, T);
        Assert.Equal((D("2026-12-11"), 3, "cashflow"), (info.NextIncome!.Value, info.Days, info.Basis));
        Assert.Equal(120m, info.Amount); // (120 + 240) / 3

        var broke = DayOne();
        Exp(broke, "cat_shopping", 1570, "2026-12-08", "w_bank");
        Assert.Equal(0m, WafraService.SafeToSpendToday(broke, T));
    }
}
