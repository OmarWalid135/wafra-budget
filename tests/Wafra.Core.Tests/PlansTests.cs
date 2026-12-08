using Wafra.Core;

namespace Wafra.Core.Tests;

public class RecurringTests : TestBase
{
    private RecurringInput Rule(string cat, decimal amt, RecurrenceFreq? freq, int? day = null, TxType type = TxType.Expense) =>
        new() { Type = type, CatId = cat, Amount = amt, Freq = freq, Day = day };

    [Fact]
    public void CatchUpDeterministicNoDuplicates()
    {
        var s = Fresh();
        var r = Rule("cat_rent", 250, RecurrenceFreq.Monthly, 5); r.WalletId = "w_bank";
        var rent = Core.AddRecurring(s, r, D("2026-09-10"));
        Assert.Equal(D("2026-10-05"), rent.NextDate);
        var p1 = Core.PostDueRecurring(s, D("2026-12-20"));
        Assert.Equal(new[] { D("2026-10-05"), D("2026-11-05"), D("2026-12-05") }, p1.Select(x => x.Date));
        Assert.Equal("rec_" + rent.Id + "_2026-10-05", p1[0].Id);
        Assert.Equal(rent.Id, p1[0].Tx!.RecurringId);
        Assert.Empty(Core.PostDueRecurring(s, D("2026-12-20")));
        Assert.Equal(3, s.Tx.Count);
        Assert.Equal(D("2027-01-05"), rent.NextDate);
        rent.NextDate = D("2026-10-05");
        Core.PostDueRecurring(s, D("2026-12-20"));
        Assert.Equal(3, s.Tx.Count);
    }

    [Fact]
    public void AnchorDayClamping()
    {
        var s = Fresh();
        var r = Rule("cat_subs", 10, RecurrenceFreq.Monthly); r.StartDate = D("2028-01-31");
        var r31 = Core.AddRecurring(s, r, D("2028-01-31"));
        Assert.Equal(31, r31.Day);
        Core.PostDueRecurring(s, D("2028-05-01"));
        Assert.Equal(new[] { D("2028-01-31"), D("2028-02-29"), D("2028-03-31"), D("2028-04-30") }, s.Tx.Select(x => x.Date));
        var s27 = Fresh();
        Core.AddRecurring(s27, Rule("cat_subs", 10, RecurrenceFreq.Monthly, 31), D("2027-01-31"));
        Core.PostDueRecurring(s27, D("2027-03-31"));
        Assert.Equal(new[] { D("2027-01-31"), D("2027-02-28"), D("2027-03-31") }, s27.Tx.Select(x => x.Date));
    }

    [Theory]
    [InlineData(RecurrenceFreq.Monthly, 32)] [InlineData(RecurrenceFreq.Monthly, 0)] [InlineData(RecurrenceFreq.Weekly, 7)] [InlineData(RecurrenceFreq.Weekly, -1)]
    public void BadDayRejected(RecurrenceFreq f, int day) => Throws(ErrorCodes.Recurring, () => Core.AddRecurring(Fresh(), Rule("cat_rent", 1, f, day)));
    [Fact] public void BadFreqRejected() => Throws(ErrorCodes.Recurring, () => Core.AddRecurring(Fresh(), Rule("cat_rent", 1, (RecurrenceFreq)7, 1)));
    [Fact] public void MissingFreqRejected() => Throws(ErrorCodes.Recurring, () => Core.AddRecurring(Fresh(), Rule("cat_rent", 1, null, 1)));
    [Fact] public void NegativeCountRejected() { var r = Rule("cat_rent", 1, RecurrenceFreq.Monthly, 1); r.RemainingCount = -1; Throws(ErrorCodes.Recurring, () => Core.AddRecurring(Fresh(), r)); }

    [Fact]
    public void WeeklyEditDeleteLimits()
    {
        var s = Fresh();
        var wk = Core.AddRecurring(s, Rule("cat_family", 5, RecurrenceFreq.Weekly, 5), D("2026-12-01"));
        Assert.Equal(D("2026-12-04"), wk.NextDate);
        Core.PostDueRecurring(s, D("2026-12-18"));
        Assert.Equal(3, s.Tx.Count);
        Core.UpdateRecurring(s, wk.Id, new RecurringPatch { Amount = 7 }, D("2026-12-18"));
        Core.PostDueRecurring(s, D("2026-12-25"));
        Assert.Equal(new[] { 5m, 5m, 5m, 7m }, s.Tx.Select(x => x.Amount));
        Core.UpdateRecurring(s, wk.Id, new RecurringPatch { Active = false });
        Assert.Empty(Core.PostDueRecurring(s, D("2027-01-31")));
        Assert.True(Core.DeleteRecurring(s, wk.Id));
        Assert.False(Core.DeleteRecurring(s, wk.Id));
        Assert.Equal(4, s.Tx.Count);
        s = Fresh();
        for (var i = 0; i < WafraService.Limits.FreeRecurring; i++) Core.AddRecurring(s, Rule("cat_bills", 1, RecurrenceFreq.Monthly, 1), D("2026-12-01"));
        Throws(ErrorCodes.ProRequired, () => Core.AddRecurring(s, Rule("cat_bills", 1, RecurrenceFreq.Monthly, 1)));
        Pro(s);
        Assert.NotNull(Core.AddRecurring(s, Rule("cat_bills", 1, RecurrenceFreq.Monthly, 1), D("2026-12-01")));
    }

    [Fact]
    public void RescheduleOnDayChange()
    {
        var s = Fresh();
        var r = Core.AddRecurring(s, Rule("cat_bills", 1, RecurrenceFreq.Monthly, 1), D("2026-12-01"));
        Core.UpdateRecurring(s, r.Id, new RecurringPatch { Day = 20 }, D("2026-12-08"));
        Assert.Equal(D("2026-12-20"), r.NextDate);
        Core.UpdateRecurring(s, r.Id, new RecurringPatch { RemainingCount = 2 });
        Assert.Equal(2, r.RemainingCount);
        Core.UpdateRecurring(s, r.Id, new RecurringPatch { RemainingCount = null });
        Assert.Null(r.RemainingCount);
        Throws(ErrorCodes.NotFound, () => Core.UpdateRecurring(s, "x", new RecurringPatch()));
    }

    [Fact]
    public void RemainingCountStops()
    {
        var s = Fresh();
        var r = Rule("cat_loan", 100, RecurrenceFreq.Monthly, 1); r.RemainingCount = 2;
        var inst = Core.AddRecurring(s, r, D("2026-10-01"));
        Core.PostDueRecurring(s, D("2027-03-01"));
        Assert.Equal(2, s.Tx.Count);
        Assert.Equal((0, false), (inst.RemainingCount, inst.Active));
    }
}

public class LoanTests : TestBase
{
    [Fact]
    public void InstallmentLoan()
    {
        var s = Pro(Fresh());
        var loan = Core.AddInstallmentLoan(s, new LoanInput { Name = "Car loan", Lender = "Arab Bank", MonthlyPayment = 180, TotalMonths = 48, StartDate = D("2026-12-05"), WalletId = "w_bank" }, D("2026-12-01"));
        var lrec = s.Recurring.Single(r => r.Id == loan.RecurringId);
        Assert.Equal(("cat_loan", (int?)48, D("2026-12-05"), loan.Id), (lrec.CatId, lrec.RemainingCount, lrec.NextDate, lrec.LoanId));
        Assert.Equal(8640m, WafraService.LoanRemaining(s, loan.Id));
        Core.PostDueRecurring(s, D("2027-02-10"));
        Assert.Equal(8100m, WafraService.LoanRemaining(s, loan.Id));
        Assert.Equal(-540m, WafraService.WalletBalance(s, "w_bank"));
        var old = Core.AddInstallmentLoan(s, new LoanInput { Name = "Phone", MonthlyPayment = 20, TotalMonths = 12, StartDate = D("2026-06-15") }, D("2026-12-01"));
        Assert.Equal(120m, WafraService.LoanRemaining(s, old.Id));
        var paid = Core.AddInstallmentLoan(s, new LoanInput { Name = "TV", MonthlyPayment = 10, TotalMonths = 10, StartDate = D("2026-06-15"), PaidInstallments = 2 }, D("2026-12-01"));
        Assert.Equal(80m, WafraService.LoanRemaining(s, paid.Id));
        Throws(ErrorCodes.Loan, () => Core.AddInstallmentLoan(s, new LoanInput { Name = "X", MonthlyPayment = 10, TotalMonths = 0, StartDate = D("2026-12-01") }));
        Throws(ErrorCodes.Loan, () => Core.AddInstallmentLoan(s, new LoanInput { Name = "X", MonthlyPayment = 0, TotalMonths = 3, StartDate = D("2026-12-01") }));
        Throws(ErrorCodes.Loan, () => Core.AddInstallmentLoan(s, new LoanInput { Name = "", MonthlyPayment = 10, TotalMonths = 3, StartDate = D("2026-12-01") }));
        Throws(ErrorCodes.Loan, () => Core.AddInstallmentLoan(s, new LoanInput { Name = "X", MonthlyPayment = 10, TotalMonths = 3 }));
        Assert.True(Core.DeleteLoan(s, old.Id));
        Assert.False(Core.DeleteLoan(s, old.Id));
        Throws(ErrorCodes.NotFound, () => WafraService.LoanRemaining(s, old.Id));
    }
}

public class GoalTests : TestBase
{
    [Fact]
    public void GoalsProgress()
    {
        var s = Fresh();
        var g1 = Core.AddGoal(s, new GoalInput { Name = "Laptop", Icon = "💻", Target = WafraService.ParseAmount("600"), Deadline = D("2027-06-08") });
        Core.AddGoal(s, new GoalInput { Name = "Umrah", Target = 3000 });
        Throws(ErrorCodes.ProRequired, () => Core.AddGoal(s, new GoalInput { Name = "Third", Target = 100 }));
        Throws(ErrorCodes.Goal, () => Core.AddGoal(Pro(Fresh()), new GoalInput { Name = "", Target = 100 }));
        Throws(ErrorCodes.Goal, () => Core.AddGoal(Pro(Fresh()), new GoalInput { Name = "x", Target = 0 }));
        g1.Created = IsoDate.LocalNoonStamp(D("2026-06-08"));
        Core.Contribute(s, g1.Id, 150, D("2026-12-01"));
        Throws(ErrorCodes.WithdrawExceeds, () => Core.Contribute(s, g1.Id, -200));
        Throws(ErrorCodes.Amount, () => Core.Contribute(s, g1.Id, 0));
        Throws(ErrorCodes.Goal, () => Core.Contribute(s, "nope", 1));
        Core.Contribute(s, g1.Id, Money.ParseSigned("-30"), D("2026-12-02"));
        var gp = Core.GoalProgress(s, g1.Id, T);
        Assert.Equal((120m, 480m, 20m, (int?)6, (decimal?)80m), (gp.Saved, gp.Remaining, gp.Pct, gp.MonthsLeft, gp.MonthlyNeeded));
        Assert.Equal(300.822m, gp.ExpectedByNow);
        Assert.Equal((GoalStatus.Behind, 0, "behind"), (gp.Status, gp.Milestone, gp.StatusKey));
        Core.Contribute(s, g1.Id, 200, T);
        gp = Core.GoalProgress(s, g1.Id, T);
        Assert.Equal((GoalStatus.OnTrack, 50), (gp.Status, gp.Milestone));
        Core.Contribute(s, g1.Id, 280, T);
        gp = Core.GoalProgress(s, g1.Id, T);
        Assert.Equal((GoalStatus.Done, 100, 100m, 0m), (gp.Status, gp.Milestone, gp.Pct, gp.Remaining));
        Assert.Equal(GoalStatus.NoDeadline, Core.GoalProgress(s, s.Goals[1].Id, T).Status);
        Assert.Null(Core.GoalProgress(s, s.Goals[1].Id, T).MonthlyNeeded);
        Core.UpdateGoal(s, g1.Id, new GoalPatch { Name = "MacBook" });
        Assert.Equal("MacBook", g1.Name);
        Core.UpdateGoal(s, g1.Id, new GoalPatch { Deadline = null });
        Assert.Null(g1.Deadline);
        Throws(ErrorCodes.Goal, () => Core.UpdateGoal(s, g1.Id, new GoalPatch { Name = " " }));
    }

    [Fact]
    public void AutoMonthly()
    {
        var s = Fresh();
        var ef = Core.AddGoal(s, new GoalInput { Name = "Emergency", Target = 2000, AutoMonthly = 50, WalletId = "w_bank", AutoDay = 2 }, D("2026-10-01"));
        Core.PostDueRecurring(s, T);
        Core.PostDueRecurring(s, T);
        Assert.Equal(new[] { D("2026-10-02"), D("2026-11-02"), D("2026-12-02") }, s.GoalTx.Select(x => x.Date));
        Assert.Empty(s.Tx);
        Assert.Equal((150m, -150m), (WafraService.GoalSaved(s, ef.Id), WafraService.WalletBalance(s, "w_bank")));
        Core.UpdateGoal(s, ef.Id, new GoalPatch { AutoMonthly = 0 });
        Assert.Empty(WafraService.ActiveRecurring(s));
        Core.UpdateGoal(s, ef.Id, new GoalPatch { AutoMonthly = 75 }, T);
        Assert.Equal(75m, WafraService.ActiveRecurring(s).Single().Amount);
        Assert.True(Core.DeleteGoal(s, ef.Id));
        Assert.Empty(WafraService.Live(s.Goals));
        Assert.Empty(WafraService.Live(s.GoalTx));
        Assert.Empty(WafraService.Live(s.Recurring));
    }
}

public class DebtTests : TestBase
{
    [Fact]
    public void Debts()
    {
        var s = Fresh();
        var ah = Core.AddDebt(s, new DebtInput { Person = "Ahmad", Phone = "0791234567", Direction = DebtDirection.Lent, Amount = 50, Date = D("2026-10-01"), DueDate = D("2026-11-01"), WalletId = "w_cash" });
        var kh = Core.AddDebt(s, new DebtInput { Person = "Khaled", Direction = DebtDirection.Borrowed, Amount = 20, Date = D("2026-12-01"), DueDate = D("2026-12-20") });
        Core.AddDebt(s, new DebtInput { Person = "Ali", Direction = DebtDirection.Lent, Amount = 5 });
        Throws(ErrorCodes.ProRequired, () => Core.AddDebt(s, new DebtInput { Person = "Zaid", Direction = DebtDirection.Lent, Amount = 5 }));
        Throws(ErrorCodes.Debt, () => Core.AddDebt(Pro(Fresh()), new DebtInput { Person = "Zaid", Direction = (DebtDirection)5, Amount = 5 }));
        Throws(ErrorCodes.Debt, () => Core.AddDebt(Pro(Fresh()), new DebtInput { Person = "", Direction = DebtDirection.Lent, Amount = 5 }));
        Core.PayDebt(s, ah.Id, 20, D("2026-11-15"));
        Assert.Equal(30m, WafraService.DebtOutstanding(s, ah.Id));
        Throws(ErrorCodes.Overpay, () => Core.PayDebt(s, ah.Id, 30.001m));
        var sum = Core.DebtsSummary(s, T);
        Assert.Equal((35m, 20m), (sum.OwedToMe, sum.IOwe));
        Assert.Equal(new[] { ("Ahmad", 37) }, sum.Overdue.Select(o => (o.Person, o.DaysOverdue)));
        Core.PayDebt(s, ah.Id, 30, T);
        Assert.True(ah.Closed);
        Throws(ErrorCodes.Overpay, () => Core.PayDebt(s, ah.Id, 1));
        Assert.Equal(0m, WafraService.WalletBalance(s, "w_cash"));
        var wa = WafraService.WhatsAppReminder(s, kh.Id, "en");
        Assert.StartsWith("https://wa.me/?text=", wa);
        var en = Uri.UnescapeDataString(wa.Split("text=")[1]);
        Assert.Contains("20.000 JOD", en);
        Assert.Contains("haven't forgotten", en);
        Assert.Contains("you!", wa); // encodeURIComponent keeps ! and '
        var ah2 = Core.AddDebt(Pro(s), new DebtInput { Person = "أحمد", Phone = "079 123 4567", Direction = DebtDirection.Lent, Amount = 50, DueDate = D("2026-11-01") });
        var wa2 = WafraService.WhatsAppReminder(s, ah2.Id, "ar");
        Assert.StartsWith("https://wa.me/962791234567?text=", wa2);
        var txt = Uri.UnescapeDataString(wa2.Split("text=")[1]);
        Assert.Contains("50.000 دينار", txt);
        Assert.Contains("2026-11-01", txt);
        Assert.Contains("تذكير", txt);
        Assert.True(Core.DeleteDebt(s, ah2.Id));
        Throws(ErrorCodes.Debt, () => WafraService.DebtOutstanding(s, ah2.Id));
    }

    [Fact]
    public void WhatsAppMatchesJsEncoding()
    {
        // node -e "var C=require('./app/core.js');var s=C.defaultState('en');var d=C.addDebt(s,{person:'Ali',phone:'00962790000000',direction:'borrowed',amount:5,dueDate:'2026-12-20'});console.log(C.whatsAppReminder(s,d.id,'en'))"
        var s = Fresh();
        var d = Core.AddDebt(s, new DebtInput { Person = "Ali", Phone = "00962790000000", Direction = DebtDirection.Borrowed, Amount = 5, DueDate = D("2026-12-20") });
        Assert.Equal("https://wa.me/962790000000?text=Hi%20Ali%2C%20just%20letting%20you%20know%20I%20haven't%20forgotten%20the%205.000%20JOD%20I%20owe%20you%3B%20I%20will%20settle%20it%20by%202026-12-20.%20Thank%20you!",
            WafraService.WhatsAppReminder(s, d.Id, "en"));
    }
}

public class AssetTests : TestBase
{
    [Fact]
    public void Assets()
    {
        var s = Fresh();
        Throws(ErrorCodes.ProRequired, () => Core.AddAsset(s, new AssetInput { Kind = AssetKind.Gold, Name = "Gold", Grams = 10, Karat = 21 }));
        Pro(s);
        Core.SetGoldPrices(s, new GoldPricesInput { K24 = 93.5m, K21 = WafraService.ParseAmount("81.800"), K18 = 70.1m }, T);
        Assert.Equal((81.8m, (DateOnly?)T), (s.Settings.GoldPrices[21], s.Settings.GoldPricesUpdated));
        var gold = Core.AddAsset(s, new AssetInput { Kind = AssetKind.Gold, Name = "Wedding gold", Grams = WafraService.ParseAmount("30"), Karat = 21 });
        Assert.Equal(2454m, WafraService.AssetValue(s, gold));
        Assert.Equal(T, gold.Date);
        var flat = Core.AddAsset(s, new AssetInput { Kind = AssetKind.Property, Name = "Apartment", Value = 60000 });
        Assert.Equal(60000m, WafraService.AssetValue(s, flat.Id));
        Throws(ErrorCodes.Asset, () => Core.AddAsset(s, new AssetInput { Kind = AssetKind.Gold, Name = "x", Grams = 5, Karat = 22 }));
        Throws(ErrorCodes.Asset, () => Core.AddAsset(s, new AssetInput { Kind = (AssetKind)9, Name = "x", Value = 5 }));
        Throws(ErrorCodes.Asset, () => Core.AddAsset(s, new AssetInput { Kind = AssetKind.Vehicle, Name = "x" }));
        Throws(ErrorCodes.Asset, () => Core.AddAsset(s, new AssetInput { Kind = AssetKind.Gold, Name = "x", Grams = -1, Karat = 21 }));
        Core.UpdateAsset(s, gold.Id, new AssetInput { Grams = 31.5m });
        Assert.Equal(2576.7m, WafraService.AssetValue(s, gold));
        Core.SetGoldPrices(s, new GoldPricesInput { K21 = 90 });
        Assert.Equal(2835m, WafraService.AssetValue(s, gold));
        Assert.Equal(93.5m, s.Settings.GoldPrices.K24);
        Assert.True(Core.DeleteAsset(s, flat.Id));
        Throws(ErrorCodes.NotFound, () => Core.UpdateAsset(s, flat.Id, new AssetInput { Value = 1 }));
    }
}

public class NetWorthAndBriefingTests : TestBase
{
    [Fact]
    public void NetWorthBreakdown()
    {
        var s = Pro(Fresh());
        Core.UpdateWallet(s, "w_bank", new WalletPatch { OpeningBalance = 1000 });
        Core.SetGoldPrices(s, new GoldPricesInput { K21 = 80 }, D("2026-12-01"));
        Core.AddAsset(s, new AssetInput { Kind = AssetKind.Gold, Name = "g", Grams = 10, Karat = 21 });
        var gg = Core.AddGoal(s, new GoalInput { Name = "G", Target = 500 });
        Core.Contribute(s, gg.Id, 100, D("2026-12-01"), "w_bank");
        Core.AddDebt(s, new DebtInput { Person = "A", Direction = DebtDirection.Lent, Amount = 50, WalletId = "w_bank", Date = D("2026-12-01") });
        Core.AddDebt(s, new DebtInput { Person = "B", Direction = DebtDirection.Borrowed, Amount = 30, Date = D("2026-12-01") });
        Core.AddInstallmentLoan(s, new LoanInput { Name = "Car", MonthlyPayment = 100, TotalMonths = 10, StartDate = D("2026-12-20"), WalletId = "w_bank" }, D("2026-12-01"));
        Assert.Equal(new NetWorth(850, 800, 100, 50, 30, 1000, 770), WafraService.NetWorth(s, T));
    }

    [Fact]
    public void Briefing()
    {
        var s = Pro(Fresh());
        Core.SetBudget(s, "cat_food", 100);
        Exp(s, "cat_food", 95, "2026-12-03");
        Core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, Amount = 250, CatId = "cat_rent", Freq = RecurrenceFreq.Monthly, Day = 11, Note = "Rent" }, D("2026-12-01"));
        Core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, Amount = 25, CatId = "cat_bills", Freq = RecurrenceFreq.Monthly, Day = 9 }, D("2026-12-01"));
        Core.AddDebt(s, new DebtInput { Person = "Ahmad", Direction = DebtDirection.Lent, Amount = 50, Date = D("2026-11-01"), DueDate = D("2026-12-01") });
        var bg = Core.AddGoal(s, new GoalInput { Name = "Laptop", Target = 600, Deadline = D("2027-02-08") });
        bg.Created = IsoDate.LocalNoonStamp(D("2026-10-08"));
        var br = Core.TodayBriefing(s, T, "en");
        Assert.True(br.Count <= 5);
        Assert.Contains(br, b => b.Kind == BriefingKind.Safe);
        Assert.True(br.Zip(br.Skip(1)).All(p => p.First.Severity <= p.Second.Severity));
        var bill = br.Single(b => b.Kind == BriefingKind.Bill && (string?)b.Params["name"] == "Rent");
        Assert.Equal((3, BriefingKeys.BillSoon, 250m), ((int)bill.Params["days"]!, bill.TitleKey, (decimal)bill.Params["amount"]!));
        var tom = br.Single(b => b.TitleKey == BriefingKeys.BillTomorrow);
        Assert.Equal(Severity.High, tom.Severity);
        Assert.Equal("Bills", tom.Params["name"]);
        Assert.Contains(br, b => b.TitleKey == BriefingKeys.DebtLentOverdue && b.Severity == Severity.High);
        Assert.Equal(Severity.High, br[0].Severity);
        Assert.All(br, b => Assert.Contains(b.TitleKey, BriefingKeys.All));
        Assert.Equal("high", br[0].SeverityKey);
    }
}

public class ProTests : TestBase
{
    [Fact]
    public async Task SignedCodeActivates()
    {
        var s = Fresh();
        Assert.False(WafraService.IsPro(s));
        var code = IssueCode("AB12CD34");
        Assert.StartsWith("WAFRA1-", code);
        Assert.True(ProCode.TryParse(code, out var parts));
        Assert.Equal(("AB12CD34", T), (parts!.Id, parts.Issued));
        Assert.True(await Core.ActivateProAsync(s, "  " + code.Insert(20, "\n ") + " ")); // whitespace from WhatsApp is ignored
        Assert.True(WafraService.IsPro(s));
        Assert.Equal(code, s.Settings.ProCode);
        Assert.Equal(new WafraLimits(FreeGoals: 2, FreeRecurring: 6, FreeWallets: 3, FreeDebts: 3, FreeMembers: 2, FreeAssets: 0), WafraService.Limits);
    }

    [Fact]
    public async Task ForgedOrMalformedCodesRejected()
    {
        var s = Fresh();
        var code = IssueCode("AB12");
        var parts = code[7..].Split('.');
        var otherPayload = ProCode.BuildPayload("ZZZZ", T);
        var tamperedPayload = "WAFRA1-" + Convert.ToBase64String(otherPayload).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + parts[1];
        var sig = Convert.FromBase64String(parts[1].Replace('-', '+').Replace('_', '/') + new string('=', (4 - parts[1].Length % 4) % 4));
        sig[10] ^= 1;
        var tamperedSig = ProCode.Format(otherPayload[..0].Concat(ProCode.BuildPayload("AB12", T)).ToArray(), sig);
        using var otherKey = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        foreach (var bad in new[] { tamperedPayload, tamperedSig, IssueCode("AB12", otherKey), "WAFRA-TEST-KT94" /* old JS FNV code */,
                     "WAFRA1-abc", "WAFRA1-.", "", "nonsense" })
        {
            var e = await Assert.ThrowsAsync<DomainException>(() => Core.ActivateProAsync(s, bad));
            Assert.Equal(ErrorCodes.ProCode, e.Code);
        }
        Assert.False(WafraService.IsPro(s));
        Assert.Equal("", s.Settings.ProCode);
    }

    [Fact]
    public async Task ProIsReVerifiedAfterReloadAndHandEditsDontCount()
    {
        var s = Fresh();
        await Core.ActivateProAsync(s, IssueCode("AB12"));
        var reloaded = WafraJson.DeserializeState(WafraJson.SerializeState(s))!;
        Assert.False(WafraService.IsPro(reloaded));                     // verification is not persisted
        Assert.True(await Core.VerifyProAsync(reloaded));
        Assert.True(WafraService.IsPro(reloaded));
        reloaded.Settings.ProCode = IssueCode("OTHER");                 // swapped in storage: not verified in this session
        Assert.False(WafraService.IsPro(reloaded));
        var noVerifier = new WafraService(Clock);
        await Assert.ThrowsAsync<DomainException>(() => noVerifier.ActivateProAsync(Fresh(), IssueCode("AB12")));
    }

    [Fact]
    public async Task ProductionKeyRejectsTestKeyCodes()
    {
        Assert.False(string.IsNullOrEmpty(ProCode.ProductionPublicKeySpki));
        var prod = new EcdsaEntitlementVerifier();
        Assert.True(ProCode.TryParse(IssueCode("AB12"), out var p));
        Assert.False(await prod.VerifyAsync(p!.Payload, p.Signature));
    }

    [Fact]
    public void CoreShipsNoCodeGenerator()
    {
        var names = typeof(WafraService).Assembly.GetTypes().SelectMany(t => t.GetMethods()).Select(m => m.Name).ToHashSet();
        Assert.DoesNotContain("MakeProCode", names);
        Assert.DoesNotContain("ProCheck", names);
        Assert.DoesNotContain("ValidateProCode", names);
        Assert.Equal(0xe40c292cu, WafraService.Fnv1a("a")); // still used for the demo seed
#pragma warning disable CS0618
        Assert.Throws<NotSupportedException>(() => WafraService.ActivatePro(Fresh(), "x"));
#pragma warning restore CS0618
    }
}
