using System.Text.Json.Nodes;
using Wafra.Core;

namespace Wafra.Core.Tests;

public sealed class V4Tests : TestBase
{
    private static readonly TimeSpan Amman = TimeSpan.FromHours(3);
    private static DateTimeOffset At(string iso, int h, int m = 0) => new(D(iso).ToDateTime(new TimeOnly(h, m)), Amman);

    /// <summary>A state with every notification type off except the ones enabled by the caller.</summary>
    private static WafraState Quiet(Action<NotificationSettings>? on = null)
    {
        var s = Fresh();
        var n = s.Settings.Notifications!;
        n.Bills = n.Debts = n.Budget = n.Goals = n.DailyNudge = false;
        on?.Invoke(n);
        return s;
    }

    private List<NotificationItem> Plan(WafraState s, DateTimeOffset now, int days = 14, int max = 60) =>
        Core.NotificationPlan(s, now, days, max).Items.ToList();

    // ================================================================ settings & migration
    [Fact]
    public void DefaultsAndJsonRoundTrip()
    {
        var s = Fresh();
        var n = s.Settings.Notifications!;
        Assert.True(n.Enabled && n.Bills && n.Debts && n.Budget && n.Goals && n.DailyNudge);
        Assert.Equal((new TimeOnly(9, 0), new TimeOnly(22, 30), new TimeOnly(7, 30)), (n.ReminderTime, n.QuietStart, n.QuietEnd));
        var r = Assert.Single(n.EntryReminders!);
        Assert.Equal(("er_evening", new TimeOnly(21, 0), 7, true), (r.Id, r.Time, r.Days.Count, r.Enabled));
        Assert.Empty(s.Settings.SetupProgress);
        Assert.False(s.Settings.TourDone || s.Settings.ChecklistDismissed);

        var json = Snap(s);
        Assert.Contains("\"reminderTime\": \"09:00\"", json);
        Assert.Contains("\"time\": \"21:00\"", json);
        var back = WafraService.Migrate(WafraJson.DeserializeState(json));
        Assert.Equal(json, Snap(back));
    }

    [Fact]
    public void MigrateFillsDefaultsAndMapsLegacyNudgeTime()
    {
        var node = JsonNode.Parse(Snap(Fresh()))!;
        node["settings"]!.AsObject().Remove("notifications");
        node["settings"]!.AsObject().Remove("setupProgress");
        var s = WafraService.Migrate(WafraJson.DeserializeState(node.ToJsonString()));
        Assert.Equal(new TimeOnly(21, 0), Assert.Single(s.Settings.Notifications!.EntryReminders!).Time);
        Assert.NotNull(s.Settings.SetupProgress);

        node["settings"]!["notifications"] = JsonNode.Parse("{\"enabled\":true,\"nudgeTime\":\"20:15\",\"quietStart\":\"23:00\"}");
        s = WafraService.Migrate(WafraJson.DeserializeState(node.ToJsonString()));
        var n = s.Settings.Notifications!;
        var r = Assert.Single(n.EntryReminders!);
        Assert.Equal(("er_evening", new TimeOnly(20, 15)), (r.Id, r.Time));
        Assert.Equal(new TimeOnly(23, 0), n.QuietStart);
        Assert.Equal(new TimeOnly(9, 0), n.ReminderTime);
        Assert.Null(n.Extra);
        Assert.DoesNotContain("nudgeTime", Snap(s));

        // existing list wins over the legacy key; repairs ids/days; caps at 6
        node["settings"]!["notifications"] = JsonNode.Parse("{\"nudgeTime\":\"20:15\",\"entryReminders\":[" +
            string.Join(",", Enumerable.Range(0, 8).Select(i => "{\"id\":\"x\",\"time\":\"1" + i + ":00\",\"days\":[3,1,1]}")) + "]}");
        n = WafraService.Migrate(WafraJson.DeserializeState(node.ToJsonString())).Settings.Notifications!;
        Assert.Equal(6, n.EntryReminders!.Count);
        Assert.Equal(6, n.EntryReminders.Select(x => x.Id).Distinct().Count());
        Assert.Equal(new[] { DayOfWeek.Monday, DayOfWeek.Wednesday }, n.EntryReminders[0].Days);
        Assert.Equal(new TimeOnly(10, 0), n.EntryReminders[0].Time);
    }

    [Fact]
    public void EntryReminderCrudAndCap()
    {
        var s = Fresh();
        var lunch = WafraService.AddEntryReminderPreset(s, "er_lunch");
        Assert.Equal(new TimeOnly(14, 30), lunch.Time);
        Assert.Same(lunch, WafraService.AddEntryReminderPreset(s, "er_lunch"));
        Assert.Equal(new[] { "er_lunch", "er_work", "er_evening" }, EntryReminderPresets.All.Select(p => p.Id));
        var c = WafraService.AddEntryReminder(s, new TimeOnly(8, 0), new[] { DayOfWeek.Friday, DayOfWeek.Friday }, "  Breakfast ");
        Assert.Equal(new[] { DayOfWeek.Friday }, c.Days); Assert.Equal("Breakfast", c.Label);
        Throws(ErrorCodes.Reminder, () => WafraService.AddEntryReminder(s, new TimeOnly(8, 0), Array.Empty<DayOfWeek>()));
        Throws(ErrorCodes.Reminder, () => WafraService.AddEntryReminder(s, new TimeOnly(8, 0), id: "er_lunch"));
        WafraService.UpdateEntryReminder(s, c.Id, time: new TimeOnly(8, 30), enabled: false, label: "");
        Assert.Equal((new TimeOnly(8, 30), false, (string?)null), (c.Time, c.Enabled, c.Label));
        Throws(ErrorCodes.Reminder, () => WafraService.UpdateEntryReminder(s, "nope"));
        WafraService.AddEntryReminder(s, new TimeOnly(10, 0));
        WafraService.AddEntryReminder(s, new TimeOnly(11, 0));
        WafraService.AddEntryReminderPreset(s, "er_work");
        Assert.Equal(WafraService.MaxEntryReminders, s.Settings.Notifications!.EntryReminders!.Count);
        Throws(ErrorCodes.Reminder, () => WafraService.AddEntryReminder(s, new TimeOnly(12, 0)));
        Assert.True(WafraService.DeleteEntryReminder(s, c.Id));
        Assert.False(WafraService.DeleteEntryReminder(s, c.Id));
        Assert.Contains(ErrorCodes.Reminder, ErrorCodes.All);
    }

    // ================================================================ setup helpers & checklist
    [Fact]
    public void SetupWalletsIsIdempotent()
    {
        var s = Pro(Fresh());
        var first = Core.ApplySetupWallets(s, new[]
        {
            new SetupWallet(WalletKind.Cash, null, 40), new SetupWallet(WalletKind.Bank, "Arab Bank", 1200.5m),
            new SetupWallet(WalletKind.Bank, "", -10), new SetupWallet(WalletKind.Ewallet, "Zain Cash", 15),
        });
        Assert.Equal(new[] { "w_cash", "w_bank", "w_setup_bank_2", "w_setup_ewallet_1" }, first.Select(w => w.Id));
        Assert.Equal(new[] { "Cash", "Arab Bank", "Bank 2", "Zain Cash" }, first.Select(w => w.Name));
        Assert.Equal(1200.5m, WafraService.WalletBalance(s, "w_bank"));
        var count = s.Wallets.Count;

        // re-run: updates in place, archives the dropped setup wallet, no duplicates
        Core.ApplySetupWallets(s, new[] { new SetupWallet(WalletKind.Cash, null, 50), new SetupWallet(WalletKind.Bank, "Arab Bank", 900) });
        Assert.Equal(count, s.Wallets.Count);
        Assert.Equal(900m, WafraService.GetWallet(s, "w_bank")!.OpeningBalance);
        Assert.True(WafraService.GetWallet(s, "w_setup_bank_2")!.Archived);
        Assert.True(WafraService.GetWallet(s, "w_setup_ewallet_1")!.Archived);
        Assert.Contains(SetupSteps.Wallets, s.Settings.SetupProgress);
        Assert.Single(s.Settings.SetupProgress);

        // free tier: 3 wallets need Pro; nothing changes on failure
        var free = Fresh();
        var snap = Snap(free);
        Throws(ErrorCodes.ProRequired, () => Core.ApplySetupWallets(free, new[]
            { new SetupWallet(WalletKind.Cash, null, 1), new SetupWallet(WalletKind.Bank, null, 1), new SetupWallet(WalletKind.Ewallet, null, 1),
              new SetupWallet(WalletKind.Bank, null, 1) }));
        Assert.Equal(snap, Snap(free));
        Throws(ErrorCodes.Wallet, () => Core.ApplySetupWallets(free, Array.Empty<SetupWallet>()));
    }

    [Fact]
    public void SetupIncomeAndBillsAreIdempotent()
    {
        var s = Pro(Fresh());
        var sal = Core.ApplySetupIncome(s, 650, 25, "w_bank")!;
        Assert.Equal(("rec_setup_salary", TxType.Income, "cat_salary", D("2026-12-25")), (sal.Id, sal.Type, sal.CatId, sal.NextDate));
        Core.ApplySetupIncome(s, 700, 25, "w_bank");
        Assert.Single(s.Recurring);
        Assert.Equal(700m, sal.Amount);
        Core.ApplySetupIncome(s, 700, 1, "w_bank");
        Assert.Equal(D("2027-01-01"), sal.NextDate);

        var bills = new[]
        {
            new SetupBill("rent", 250, 2), new SetupBill("internet", 25, 10, "w_bank", "Fiber"),
            new SetupBill("loan", 180, 5, Name: "Car loan", Months: 24), new SetupBill("subs", 0, 1),
        };
        var rules = Core.ApplySetupBills(s, bills);
        Assert.Equal(new[] { "rec_setup_bill_rent", "rec_setup_bill_internet", "rec_setup_bill_loan" }, rules.Select(r => r.Id));
        Assert.Equal("cat_bills", rules[1].CatId);
        var loan = Assert.Single(s.Loans);
        Assert.Equal(("loan_setup_loan", "Car loan", 24, "rec_setup_bill_loan"), (loan.Id, loan.Name, loan.TotalMonths, loan.RecurringId));
        Assert.Equal(24, rules[2].RemainingCount);
        var snap = Snap(s);

        // identical re-run: same ids and values (only sync stamps move)
        Core.ApplySetupBills(s, bills);
        Assert.Equal(4, s.Recurring.Count);
        Assert.Single(s.Loans);

        // re-run without the loan and with a changed rent: loan + rule removed, rent updated
        Core.ApplySetupBills(s, new[] { new SetupBill("rent", 275, 2), new SetupBill("internet", 25, 10, "w_bank", "Fiber") });
        Assert.Equal(275m, WafraService.Find(s.Recurring, "rec_setup_bill_rent")!.Amount);
        Assert.Null(WafraService.Find(s.Recurring, "rec_setup_bill_loan"));
        Assert.Empty(WafraService.Live(s.Loans));
        Assert.True(WafraService.Find(s.Recurring, "rec_setup_salary")!.Active);

        // adding it back revives the same ids
        Core.ApplySetupBills(s, bills);
        Assert.Equal(4, s.Recurring.Count);
        Assert.Single(s.Loans);
        Assert.False(s.Loans[0].Deleted);
        Assert.NotEqual(snap, Snap(s));

        Throws(ErrorCodes.Loan, () => Core.ApplySetupBills(s, new[] { new SetupBill("loan", 100, 5) }));
        Throws(ErrorCodes.Category, () => Core.ApplySetupBills(s, new[] { new SetupBill("salary", 100, 5) }));
        Throws(ErrorCodes.Recurring, () => Core.ApplySetupBills(s, new[] { new SetupBill("rent", 100, 32) }));
        Assert.Equal(4, WafraService.Live(s.Recurring).Count());

        // posting twice after a re-run never duplicates
        Core.PostDueRecurring(s, D("2027-01-03"));
        Core.ApplySetupBills(s, bills);
        Core.PostDueRecurring(s, D("2027-01-03"));
        Assert.Single(s.Tx, t => t.RecurringId == "rec_setup_bill_rent");

        Assert.Equal(new[] { "income", "bills" }, s.Settings.SetupProgress);
        Assert.Null(Core.ApplySetupIncome(s, 0, 1));
        Assert.Null(WafraService.Find(s.Recurring, "rec_setup_salary"));
    }

    [Fact]
    public void SetupRespectsFreeRecurringLimit()
    {
        var s = Fresh();
        Core.ApplySetupIncome(s, 500, 1);
        SetupBill[] Bills(int n, decimal amt) => Enumerable.Range(0, n).Select(i => new SetupBill("bills", amt, 1)).ToArray();
        // income sources never count: salary + 6 bills is free, a 7th bill needs Pro
        Throws(ErrorCodes.ProRequired, () => Core.ApplySetupBills(s, Bills(7, 1)));
        Assert.Single(s.Recurring);
        Core.ApplySetupBills(s, Bills(6, 1));
        Core.ApplySetupBills(s, Bills(6, 2)); // re-run at the limit is fine
        Assert.Equal(7, s.Recurring.Count);
    }

    [Fact]
    public void RealisticHouseholdFinishesTheWizardOnFree()
    {
        var s = Fresh("ar");
        Assert.False(Core.HasPro(s));
        Core.ApplySetupWallets(s, new[] { new SetupWallet(WalletKind.Cash, null, 60), new SetupWallet(WalletKind.Bank, null, 900), new SetupWallet(WalletKind.Ewallet, null, 15) });
        Core.ApplySetupIncome(s, 650, 25, "w_bank");
        Core.ApplySetupBills(s, new[]
        {
            new SetupBill("rent", 250, 1, "w_bank"), new SetupBill("loan", 180, 5, "w_bank", Months: 36),
            new SetupBill("internet", 25, 10), new SetupBill("phone", 10, 15), new SetupBill("subs", 7, 20),
        });
        Core.ApplySetupHousehold(s, "عمر", "سارة");
        Core.AddGoal(s, new GoalInput { Name = "Emergency fund", Target = 1000 });
        Core.AddGoal(s, new GoalInput { Name = "Hajj", Target = 3000 });
        Assert.Equal((3, 6, 2, 2), (WafraService.ActiveWallets(s).Count(), WafraService.ActiveRecurring(s).Count(), s.Settings.Members.Count, s.Goals.Count));
        Assert.Single(s.Loans);
        Throws(ErrorCodes.ProRequired, () => Core.AddAsset(s, new AssetInput { Kind = AssetKind.Gold, Name = "Gold", Grams = 10, Karat = 21 }));
    }

    [Fact]
    public void SetupChecklistFollowsTheData()
    {
        var s = Pro(Fresh());
        Assert.Equal(new[] { "wallets", "salary", "bills", "budget", "goal", "partner", "notifications" }, Core.SetupChecklist(s).Select(i => i.Key));
        Assert.All(Core.SetupChecklist(s), i => Assert.False(i.Done));
        Assert.True(Core.ShowSetupChecklist(s));
        Assert.Equal("setup_item_salary", Core.SetupChecklist(s)[1].TitleKey);

        Core.ApplySetupWallets(s, new[] { new SetupWallet(WalletKind.Cash, null, 0) });
        Core.ApplySetupIncome(s, 500, 1);
        Core.ApplySetupBills(s, new[] { new SetupBill("rent", 200, 1) });
        Exp(s, "cat_coffee", 3, "2026-12-07");
        Assert.Equal("wafra://budget/cat_coffee", Core.SetupChecklist(s)[3].DeepLink);
        Core.SetBudget(s, "cat_coffee", 30);
        Core.AddGoal(s, new GoalInput { Name = "Laptop", Target = 800 });
        Core.ApplySetupHousehold(s, "Omar", "Sara");
        Assert.Equal(new[] { "Omar", "Sara" }, s.Settings.Members.Select(m => m.Name));
        var items = Core.SetupChecklist(s);
        Assert.All(items.Take(6), i => Assert.True(i.Done, i.Key));
        Assert.False(items[6].Done);
        WafraService.MarkSetupStep(s, SetupSteps.Notifications);
        Assert.False(Core.ShowSetupChecklist(s));

        var d = Fresh();
        d.Settings.ChecklistDismissed = true;
        Assert.False(Core.ShowSetupChecklist(d));
        Core.AddMember(d, "Ali");
        Throws(ErrorCodes.ProRequired, () => Core.ApplySetupHousehold(d, "Omar", "Sara"));
    }

    // ================================================================ notification plan
    [Fact]
    public void PlanIsDeterministicSortedAndCapped()
    {
        var s = Pro(Fresh());
        Core.ApplySetupIncome(s, 500, 1);
        Core.ApplySetupBills(s, new[] { new SetupBill("rent", 250, 10), new SetupBill("internet", 25, 12) });
        Core.AddDebt(s, new DebtInput { Person = "Ali", Direction = DebtDirection.Lent, Amount = 20, Date = D("2026-12-01"), DueDate = D("2026-12-11") });
        var now = At("2026-12-08", 10);
        var a = Plan(s, now); var b = Plan(s, now);
        Assert.Equal(a.Select(x => (x.Id, x.Key, x.FireAt)), b.Select(x => (x.Id, x.Key, x.FireAt)));
        Assert.Equal(a.OrderBy(x => x.FireAt).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key), a.Select(x => x.Key));
        Assert.All(a, x => Assert.True(x.FireAt > now.DateTime && x.FireAt <= now.DateTime.AddDays(14)));
        Assert.All(a, x => Assert.Equal(WafraService.NotificationId(x.Key), x.Id));
        Assert.Equal(a.Count, a.Select(x => x.Id).Distinct().Count());
        Assert.All(a, x => Assert.Contains(x.TitleKey, NotificationKeys.All));
        Assert.All(a, x => Assert.Contains(x.BodyKey, NotificationKeys.All));
        Assert.All(a, x => Assert.Contains(x.Kind, new[] { "bill", "debt", "budget", "goal", "entry" }));

        var bills = a.Where(x => x.Kind == "bill").Select(x => (x.Key, x.FireAt)).ToList();
        Assert.Equal(new[]
        {
            ("bill:rec_setup_bill_rent:2026-12-10:before", new DateTime(2026, 12, 9, 9, 0, 0)),
            ("bill:rec_setup_bill_rent:2026-12-10:due", new DateTime(2026, 12, 10, 9, 0, 0)),
            ("bill:rec_setup_bill_internet:2026-12-12:before", new DateTime(2026, 12, 11, 9, 0, 0)),
            ("bill:rec_setup_bill_internet:2026-12-12:due", new DateTime(2026, 12, 12, 9, 0, 0)),
        }, bills);
        var rent = a.First(x => x.Key == "bill:rec_setup_bill_rent:2026-12-10:due");
        Assert.Equal(("notif_bill_today_title", "notif_bill_today_body", "wafra://recurring/rec_setup_bill_rent"), (rent.TitleKey, rent.BodyKey, rent.DeepLink));
        Assert.Equal(250m, rent.Params["amount"]);

        var debts = a.Where(x => x.Kind == "debt").Select(x => x.Key).ToList();
        Assert.Equal(new[] { "debt:" + s.Debts[0].Id + ":2026-12-11:before", "debt:" + s.Debts[0].Id + ":2026-12-11:due",
            "debt:" + s.Debts[0].Id + ":2026-12-18:overdue" }, debts);
        Assert.Equal("notif_debt_lent_due_title", a.First(x => x.Kind == "debt").TitleKey);

        // ids are stable across calls with a different "now" (same item → same key and id)
        var later = Plan(s, At("2026-12-09", 12));
        Assert.Equal(rent.Id, later.First(x => x.Key == rent.Key).Id);

        // the cap keeps the earliest items
        var capped = Plan(s, now, max: 3);
        Assert.Equal(a.Take(3).Select(x => x.Key), capped.Select(x => x.Key));
        Assert.Empty(Plan(s, now, days: 0));

        s.Settings.Notifications!.Enabled = false;
        Assert.Empty(Plan(s, now));
    }

    [Fact]
    public void LoanBillsRespectRemainingCountAndLinkToLoan()
    {
        var s = Pro(Quiet(n => n.Bills = true));
        Core.ApplySetupBills(s, new[] { new SetupBill("loan", 100, 10, Months: 1) });
        var p = Plan(s, At("2026-12-08", 10), days: 60);
        Assert.Equal(new[] { "bill:rec_setup_bill_loan:2026-12-10:before", "bill:rec_setup_bill_loan:2026-12-10:due" }, p.Select(x => x.Key));
        Assert.Equal("wafra://loans/loan_setup_loan", p[0].DeepLink);
    }

    [Fact]
    public void QuietHoursShiftToQuietEnd()
    {
        var q0 = new TimeOnly(22, 30); var q1 = new TimeOnly(7, 30);
        Assert.Equal(new DateTime(2026, 12, 9, 7, 30, 0), WafraService.ApplyQuietHours(new DateTime(2026, 12, 8, 23, 0, 0), q0, q1));
        Assert.Equal(new DateTime(2026, 12, 9, 7, 30, 0), WafraService.ApplyQuietHours(new DateTime(2026, 12, 9, 6, 0, 0), q0, q1));
        Assert.Equal(new DateTime(2026, 12, 9, 7, 30, 0), WafraService.ApplyQuietHours(new DateTime(2026, 12, 9, 7, 30, 0), q0, q1));
        Assert.Equal(new DateTime(2026, 12, 8, 22, 29, 0), WafraService.ApplyQuietHours(new DateTime(2026, 12, 8, 22, 29, 0), q0, q1));
        Assert.Equal(new DateTime(2026, 12, 8, 15, 0, 0), WafraService.ApplyQuietHours(new DateTime(2026, 12, 8, 13, 0, 0), new TimeOnly(12, 0), new TimeOnly(15, 0)));
        Assert.Equal(new DateTime(2026, 12, 8, 23, 0, 0), WafraService.ApplyQuietHours(new DateTime(2026, 12, 8, 23, 0, 0), q0, q0));

        var s = Quiet(n => { n.DailyNudge = true; n.Bills = true; n.ReminderTime = new TimeOnly(6, 0); });
        WafraService.UpdateEntryReminder(s, "er_evening", time: new TimeOnly(23, 15));
        Core.ApplySetupBills(s, new[] { new SetupBill("rent", 100, 10) });
        var p = Plan(s, At("2026-12-08", 10), days: 2);
        Assert.Equal(new[]
        {
            ("bill:rec_setup_bill_rent:2026-12-10:before", new DateTime(2026, 12, 9, 7, 30, 0)),
            ("entry:er_evening:2026-12-08", new DateTime(2026, 12, 9, 7, 30, 0)),
            ("bill:rec_setup_bill_rent:2026-12-10:due", new DateTime(2026, 12, 10, 7, 30, 0)),
            ("entry:er_evening:2026-12-09", new DateTime(2026, 12, 10, 7, 30, 0)),
        }, p.Select(x => (x.Key, x.FireAt)));
    }

    [Fact]
    public void EntryRemindersFollowDaysAndPresets()
    {
        var s = Quiet(n => n.DailyNudge = true);
        WafraService.AddEntryReminderPreset(s, "er_lunch");
        WafraService.UpdateEntryReminder(s, "er_lunch", days: new[] { DayOfWeek.Sunday, DayOfWeek.Thursday });
        var p = Plan(s, At("2026-12-08", 10), days: 7); // Tue 8th → Tue 15th 10:00
        Assert.Equal(new[] { "entry:er_lunch:2026-12-10", "entry:er_lunch:2026-12-13" }, p.Where(x => x.Key.StartsWith("entry:er_lunch")).Select(x => x.Key));
        Assert.Equal(7, p.Count(x => x.Key.StartsWith("entry:er_evening")));
        var e = p[0];
        Assert.Equal(("entry", "notif_entry_title", "notif_entry_body", "wafra://add"), (e.Kind, e.TitleKey, e.BodyKey, e.DeepLink));
        Assert.Equal("entry_preset_evening", e.Params["label"]);
        Assert.Equal("21:00", e.Params["time"]);

        WafraService.UpdateEntryReminder(s, "er_evening", enabled: false);
        Assert.All(Plan(s, At("2026-12-08", 10), days: 7), x => Assert.StartsWith("entry:er_lunch", x.Key));
        s.Settings.Notifications!.DailyNudge = false;
        Assert.Empty(Plan(s, At("2026-12-08", 10), days: 7));
    }

    [Fact]
    public void EntryRemindersSmartSkip()
    {
        var s = Quiet(n => n.DailyNudge = true);
        WafraService.AddEntryReminderPreset(s, "er_lunch"); // 14:30, evening 21:00 is the last of the day
        var now = At("2026-12-08", 9);

        // a tx created at 12:00 (within 3 h before 14:30) skips lunch; being dated today it also skips the evening (last) reminder
        Clock.Now = At("2026-12-08", 12);
        Exp(s, "cat_coffee", 2, "2026-12-08");
        var keys = Plan(s, now, days: 2).Select(x => x.Key).ToList();
        Assert.DoesNotContain("entry:er_lunch:2026-12-08", keys);
        Assert.DoesNotContain("entry:er_evening:2026-12-08", keys);
        Assert.Contains("entry:er_lunch:2026-12-09", keys);
        Assert.Contains("entry:er_evening:2026-12-09", keys);

        // created at 10:00 (4.5 h before lunch) dated yesterday: lunch fires, evening fires (no tx dated today)
        var t = s.Tx[0];
        t.Created = IsoDate.Stamp(At("2026-12-08", 10)); t.Date = D("2026-12-07");
        keys = Plan(s, now, days: 1).Select(x => x.Key).ToList();
        Assert.Contains("entry:er_lunch:2026-12-08", keys);
        Assert.Contains("entry:er_evening:2026-12-08", keys);

        // created 19:00 yesterday-dated: within 3 h of the evening reminder → skipped; lunch unaffected
        t.Created = IsoDate.Stamp(At("2026-12-08", 19));
        keys = Plan(s, now, days: 1).Select(x => x.Key).ToList();
        Assert.Contains("entry:er_lunch:2026-12-08", keys);
        Assert.DoesNotContain("entry:er_evening:2026-12-08", keys);

        // recurring auto-posts are not "logged by the user"
        t.RecurringId = "rec_x"; t.Date = D("2026-12-08");
        keys = Plan(s, now, days: 1).Select(x => x.Key).ToList();
        Assert.Contains("entry:er_evening:2026-12-08", keys);
    }

    [Fact]
    public void BudgetAlertsFireOncePerCategoryPerMonth()
    {
        var s = Quiet(n => n.Budget = true);
        Core.SetBudget(s, "cat_coffee", 10);
        Core.SetBudget(s, "cat_rent", 100);
        Clock.Now = At("2026-12-08", 8);
        Exp(s, "cat_coffee", 9.2m, "2026-12-08");   // 92% at 08:00 → today 09:00
        Exp(s, "cat_rent", 95, "2026-12-08");       // monthly-kind: near is not alerted
        var p = Plan(s, At("2026-12-08", 8, 30));
        var near = Assert.Single(p);
        Assert.Equal(("budget:cat_coffee:2026-12:near", new DateTime(2026, 12, 8, 9, 0, 0), "notif_budget_near_title", "wafra://budget/cat_coffee"),
            (near.Key, near.FireAt, near.TitleKey, near.DeepLink));
        Assert.Equal(92m, near.Params["pct"]);

        // once it has fired it is not repeated
        Assert.Empty(Plan(s, At("2026-12-08", 9, 30)));

        // over at 15:00 → next 09:00
        Clock.Now = At("2026-12-08", 15);
        Exp(s, "cat_coffee", 1, "2026-12-08");
        Exp(s, "cat_rent", 10, "2026-12-08");
        p = Plan(s, At("2026-12-08", 15, 1));
        Assert.Equal(new[] { ("budget:cat_coffee:2026-12:over", "notif_budget_over_title"), ("budget:cat_rent:2026-12:over", "notif_budget_over_title") },
            p.Select(x => (x.Key, x.TitleKey)));
        Assert.All(p, x => Assert.Equal(new DateTime(2026, 12, 9, 9, 0, 0), x.FireAt));
    }

    [Fact]
    public void GoalBehindIsWeekly()
    {
        var s = Quiet(n => n.Goals = true);
        Clock.Now = At("2026-10-01", 12);
        var g = Core.AddGoal(s, new GoalInput { Name = "Hajj", Target = 1200, Deadline = D("2027-06-01") }, D("2026-10-01"));
        var p = Plan(s, At("2026-12-08", 10), days: 14);
        // goal started Thu 2026-10-01 → Thursdays
        Assert.Equal(new[] { "goal:" + g.Id + ":2026-12-10", "goal:" + g.Id + ":2026-12-17" }, p.Select(x => x.Key));
        Assert.Equal(("notif_goal_behind_title", "wafra://goals/" + g.Id), (p[0].TitleKey, p[0].DeepLink));
        Core.Contribute(s, g.Id, 600, D("2026-12-01"));
        Assert.Empty(Plan(s, At("2026-12-08", 10), days: 14));
    }

    [Fact]
    public void IdCollisionsAreResolvedDeterministically()
    {
        Assert.InRange(WafraService.NotificationId("bill:x:2026-12-10:due"), 0, int.MaxValue);
        Assert.Equal(WafraService.NotificationId("k"), WafraService.NotificationId("k"));
        var s = Quiet(n => n.DailyNudge = true);
        var p = Plan(s, At("2026-12-08", 10), days: 14);
        Assert.Equal(p.Count, p.Select(x => x.Id).Distinct().Count());
    }

    // ================================================================ brief_posted regression
    [Fact]
    public void PostedBriefingGroupsCatchUpByRule()
    {
        var s = Fresh("ar");
        Core.LoadDemo(s, T);
        // catch-up posts exactly one salary per month (Oct, Nov, Dec), never three for today
        var omar = s.Tx.Where(t => t.RecurringId == "demo_rec_salary_omar").Select(t => t.Date).ToList();
        Assert.Equal(omar.Distinct().Count(), omar.Count);
        Assert.Equal(omar.Count, omar.Select(d => (d.Year, d.Month)).Distinct().Count());
        Assert.Single(omar, d => d == T.AddDays(-7)); // Dec 1st

        var posted = Core.TodayBriefing(s, T).Single(b => b.TitleKey == BriefingKeys.Posted);
        var names = Assert.IsType<List<string>>(posted.Params["names"]);
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Contains("راتب عمر ×" + omar.Count, names);
        Assert.DoesNotContain("راتب عمر", names);
        var counts = Assert.IsType<List<int>>(posted.Params["counts"]);
        Assert.Equal(names.Count, counts.Count);
        Assert.True((int)posted.Params["occurrences"]! >= (int)posted.Params["count"]!);
    }
}
