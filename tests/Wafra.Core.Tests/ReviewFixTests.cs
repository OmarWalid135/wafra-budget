using System.Text.Json.Nodes;
using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>Regression tests for the ChatGPT review of 39eff5e (docs/CODE-REVIEW.md, Review 1).</summary>
public class W05CurrencyLockTests : TestBase
{
    [Fact]
    public void SetCurrencyOnlyWhileLedgerIsEmpty()
    {
        var s = Fresh();
        Assert.True(WafraService.CanChangeCurrency(s));
        Assert.Equal("USD", WafraService.SetCurrency(s, "usd"));
        Assert.Equal("USD", s.Settings.Currency);
        Throws(ErrorCodes.Currency, () => WafraService.SetCurrency(s, "XYZ"));
        Exp(s, "cat_food", 1.25m, "2026-12-01");
        Assert.False(WafraService.CanChangeCurrency(s));
        Throws(ErrorCodes.Currency, () => WafraService.SetCurrency(s, "JOD"));
        Assert.Equal("USD", WafraService.SetCurrency(s, "USD")); // same currency: no-op
        Assert.Equal("USD", s.Settings.Currency);
    }

    public static TheoryData<string> Locks => new() { "tx", "deletedTx", "opening", "budget", "goal", "debt", "recurring", "asset", "gold", "loan" };

    [Theory, MemberData(nameof(Locks))]
    public void AnyMonetaryDataLocksCurrency(string what)
    {
        var s = Pro(Fresh());
        switch (what)
        {
            case "tx": Exp(s, "cat_food", 1, "2026-12-01"); break;
            case "deletedTx": Core.DeleteTx(s, Exp(s, "cat_food", 1, "2026-12-01").Id); break;
            case "opening": Core.UpdateWallet(s, "w_bank", new WalletPatch { OpeningBalance = 5 }); break;
            case "budget": Core.SetBudget(s, "cat_food", 50); break;
            case "goal": Core.AddGoal(s, new GoalInput { Name = "G", Target = 10 }); break;
            case "debt": Core.AddDebt(s, new DebtInput { Person = "A", Direction = DebtDirection.Lent, Amount = 5 }); break;
            case "recurring": Core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, CatId = "cat_rent", Amount = 5, Freq = RecurrenceFreq.Monthly, Day = 1 }); break;
            case "asset": Core.AddAsset(s, new AssetInput { Kind = AssetKind.Property, Name = "Flat", Value = 5 }); break;
            case "gold": Core.SetGoldPrices(s, new GoldPricesInput { K21 = 80 }); break;
            case "loan": Core.AddInstallmentLoan(s, new LoanInput { Name = "Car", MonthlyPayment = 5, TotalMonths = 2, StartDate = T }); break;
        }
        Assert.False(WafraService.CanChangeCurrency(s));
        Throws(ErrorCodes.Currency, () => WafraService.SetCurrency(s, "USD"));
    }

    [Fact]
    public void ImportMismatchRefusedUnlessDestinationIsEmpty()
    {
        var usd = Fresh("en"); WafraService.SetCurrency(usd, "USD"); Exp(usd, "cat_food", 2.5m, "2026-12-01");
        var file = Core.ExportJson(usd);
        var dst = Fresh("en");
        Core.UpdateWallet(dst, "w_bank", new WalletPatch { OpeningBalance = 100 }); // money but no tx (old guard only counted tx)
        var before = Snap(dst);
        Throws(ErrorCodes.Currency, () => Core.ImportJson(dst, file));
        Throws(ErrorCodes.Currency, () => Core.MergeHousehold(dst, file));
        Assert.Equal(before, Snap(dst));
        var empty = Fresh("en");
        Core.ImportJson(empty, file);
        Assert.Equal("USD", empty.Settings.Currency);
        var weird = JsonNode.Parse(file)!; weird["state"]!["settings"]!["currency"] = "XYZ";
        Throws(ErrorCodes.Currency, () => Core.ImportJson(Fresh("en"), weird.ToJsonString()));
    }
}

public class W06MoneyRangeTests : TestBase
{
    private string Backup()
    {
        var s = Pro(Fresh("en"));
        Core.LoadDemo(s, T);
        return Core.ExportJson(s);
    }

    public static TheoryData<string, string, string, object> BadMoney => new()
    {
        { "wallets", "0", "openingBalance", 1e20 },
        { "wallets", "0", "openingBalance", 1.2345 },
        { "tx", "0", "amount", 1.0001 },
        { "tx", "0", "amount", -5 },
        { "tx", "0", "amount", 2e9 },
        { "categories", "1", "budget", -1 },
        { "categories", "1", "budget", 0.0005 },
        { "recurring", "0", "amount", 0 },
        { "recurring", "0", "remainingCount", 1000000 },
        { "goals", "0", "target", 1e15 },
        { "goals", "2", "autoMonthly", -50 },
        { "goalTx", "0", "amount", 0 },
        { "goalTx", "0", "amount", 1e12 },
        { "debts", "0", "amount", -50 },
        { "debtPayments", "0", "amount", 0 },
        { "loans", "0", "monthlyPayment", 1e10 },
        { "loans", "0", "totalMonths", 100000 },
        { "assets", "0", "grams", 30.0001 },
        { "assets", "1", "value", -1 },
        { "assets", "1", "purchaseValue", 1e11 },
    };

    [Theory, MemberData(nameof(BadMoney))]
    public void EveryMonetaryFieldIsRangeChecked(string coll, string index, string field, object value)
    {
        var node = JsonNode.Parse(Backup())!;
        var arr = node["state"]![coll]!.AsArray();
        if (arr.Count == 0) // demo has no debt payments: add one so the field is present
            arr.Add(JsonNode.Parse("""{"id":"p1","debtId":"demo_debt_ahmad","amount":5,"date":"2026-12-01"}"""));
        arr[int.Parse(index)]![field] = JsonValue.Create(Convert.ToDecimal(value));
        var dst = Fresh("en");
        var before = Snap(dst);
        var e = Assert.Throws<DomainException>(() => Core.ImportJson(dst, node.ToJsonString()));
        Assert.Equal(ErrorCodes.Backup, e.Code);
        Assert.StartsWith(coll, e.Detail);
        Assert.Equal(before, Snap(dst));
    }

    [Fact]
    public void GoldPricesRangeChecked()
    {
        var node = JsonNode.Parse(Backup())!;
        node["state"]!["settings"]!["goldPrices"]!["21"] = 81.8001m;
        Throws(ErrorCodes.Backup, () => Core.ImportJson(Fresh("en"), node.ToJsonString()));
    }

    [Fact]
    public void MinorUnitArithmeticIsOverflowChecked()
    {
        Assert.Throws<OverflowException>(() => Money.ToMinor(decimal.MaxValue / 10, "JOD"));
        var s = Fresh(); // absurd values injected past validation: Core sums must throw, never wrap around
        s.Wallets[0].OpeningBalance = 9_000_000_000_000_000m; s.Wallets[1].OpeningBalance = 9_000_000_000_000_000m;
        Assert.Throws<OverflowException>(() => WafraService.NetWorth(s));
    }

    [Fact]
    public void MaxValidValuesImportAndCompute()
    {
        var s = Pro(Fresh("en"));
        Core.UpdateWallet(s, "w_bank", new WalletPatch { OpeningBalance = -Money.MaxAmount });
        for (var i = 0; i < 20; i++) Inc(s, "cat_salary", Money.MaxAmount, "2026-12-01", "w_bank");
        var dst = Fresh("en");
        Core.ImportJson(dst, Core.ExportJson(s));
        Assert.Equal(19 * Money.MaxAmount, WafraService.WalletBalance(dst, "w_bank"));
        Assert.Equal(20 * Money.MaxAmount, WafraService.MonthSummary(dst, T).Income);
    }
}

public class W07RecurringFailureTests : TestBase
{
    private (WafraState s, Recurring r) Rule()
    {
        var s = Fresh("en");
        var r = Core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, CatId = "cat_rent", Amount = 250, Freq = RecurrenceFreq.Monthly, Day = 5, WalletId = "w_bank", RemainingCount = 10 }, D("2026-10-01"));
        return (s, r);
    }

    [Fact]
    public void PostingFailurePausesWithoutAdvancing()
    {
        var (s, r) = Rule();
        r.WalletId = "w_gone"; // stale reference (e.g. merged from another device)
        var posted = Core.PostDueRecurring(s, T);
        Assert.Empty(posted);
        Assert.Empty(s.Tx);
        Assert.Equal((false, ErrorCodes.Wallet, D("2026-10-05"), (int?)10), (r.Active, r.PausedReason, r.NextDate, r.RemainingCount));
        Assert.Empty(Core.PostDueRecurring(s, T)); // stays paused
        var br = Core.TodayBriefing(s, T, "en");
        var item = br.Single(b => b.Kind == BriefingKind.RecurringPaused);
        Assert.Equal((BriefingKeys.RecurringPaused, Severity.High, "err_wallet", "Rent"), (item.TitleKey, item.Severity, (string)item.Params["reason"]!, (string)item.Params["name"]!));
        Assert.Contains(BriefingKeys.RecurringPaused, BriefingKeys.All);
        Assert.Equal("recurring_paused", item.KindKey);
        // fix + resume: NextDate kept, so every missed month is caught up
        Core.UpdateRecurring(s, r.Id, new RecurringPatch { WalletId = "w_bank", Active = true }, T);
        Assert.Null(r.PausedReason);
        Assert.Equal(D("2026-10-05"), r.NextDate);
        Assert.Equal(new[] { D("2026-10-05"), D("2026-11-05"), D("2026-12-05") }, Core.PostDueRecurring(s, T).Select(p => p.Date));
        Assert.Equal(7, r.RemainingCount);
        Assert.DoesNotContain(Core.TodayBriefing(s, T), b => b.Kind == BriefingKind.RecurringPaused);
    }

    [Fact]
    public void FailureMidCatchUpKeepsEarlierPosts()
    {
        var (s, r) = Rule();
        Core.PostDueRecurring(s, D("2026-10-31"));
        Assert.Single(s.Tx);
        r.CatId = "cat_salary"; // type/category mismatch → err_category
        Core.PostDueRecurring(s, T);
        Assert.Equal((false, ErrorCodes.Category, D("2026-11-05"), (int?)9), (r.Active, r.PausedReason, r.NextDate, r.RemainingCount));
    }

    [Fact]
    public void ArchivedGoalPausesGoalRule()
    {
        var s = Fresh("en");
        var g = Core.AddGoal(s, new GoalInput { Name = "EF", Target = 1000, AutoMonthly = 50, WalletId = "w_bank", AutoDay = 2 }, D("2026-10-01"));
        Core.UpdateGoal(s, g.Id, new GoalPatch { Archived = true });
        Core.PostDueRecurring(s, T);
        var r = s.Recurring.Single();
        Assert.Equal((false, ErrorCodes.Goal, D("2026-10-02")), (r.Active, r.PausedReason, r.NextDate));
        Assert.Empty(s.GoalTx);
    }

    [Fact]
    public void ExistingOccurrenceAdvancesWithoutPosting()
    {
        var (s, r) = Rule();
        Core.AddTx(s, new TxInput { Id = "rec_" + r.Id + "_2026-10-05", Type = TxType.Expense, CatId = "cat_rent", Amount = 250, Date = D("2026-10-05"), WalletId = "w_bank" });
        var posted = Core.PostDueRecurring(s, D("2026-10-31"));
        Assert.Empty(posted);
        // W38: an existing record's installment was settled by whoever created it; catch-up advances past it without consuming one
        Assert.Equal((true, (string?)null, D("2026-11-05"), (int?)10), (r.Active, r.PausedReason, r.NextDate, r.RemainingCount));
    }

    public static TheoryData<string, string, string> BadRefs => new()
    {
        { "recurring", "walletId", "w_nope" },
        { "loans", "recurringId", "rec_nope" },
        { "loans", "walletId", "w_nope" },
        { "goalTx", "walletId", "w_nope" },
        { "goals", "walletId", "w_nope" },
        { "debts", "walletId", "w_nope" },
    };

    [Theory, MemberData(nameof(BadRefs))]
    public void ImportValidatesReferences(string coll, string field, string value)
    {
        var src = Pro(Fresh("en")); Core.LoadDemo(src, T);
        var node = JsonNode.Parse(Core.ExportJson(src))!;
        node["state"]![coll]![0]![field] = value;
        var e = Assert.Throws<DomainException>(() => Core.ImportJson(Fresh("en"), node.ToJsonString()));
        Assert.Equal((ErrorCodes.Backup, $"{coll}[0]"), (e.Code, e.Detail));
    }
}

public class W08NewerSchemaTests : TestBase
{
    [Fact]
    public void MigrateRefusesNewerSchemaWithoutStamping()
    {
        var json = """{"version":3,"settings":{"lang":"en","currency":"JOD"},"categories":[],"tx":[],"futureThing":{"x":1}}""";
        var s = WafraJson.DeserializeState(json)!;
        var e = Assert.Throws<DomainException>(() => WafraService.Migrate(s));
        Assert.Equal(ErrorCodes.NewerVersion, e.Code);
        Assert.Equal("err_newer_version", e.Code);
        Assert.Contains(ErrorCodes.NewerVersion, ErrorCodes.All);
        Assert.Equal(3, s.Version);
        Assert.Empty(s.Categories);
        Assert.Contains("futureThing", WafraJson.SerializeState(s));
    }

    [Theory]
    [InlineData("""{"version":2,"tx":[]}""", 2)]
    [InlineData("""{"version":3}""", 3)]
    [InlineData("""{"app":"wafra","version":2,"state":{"version":5}}""", 5)]
    [InlineData("""{"app":"wafra","version":1,"state":{}}""", 1)]
    [InlineData("""{"tx":[]}""", null)]
    [InlineData("not json", null)]
    [InlineData("", null)]
    [InlineData("[1,2]", null)]
    public void PeekVersion(string json, int? expected) => Assert.Equal(expected, WafraJson.PeekVersion(json));

    [Fact]
    public void ImportOfNewerStateRefused()
    {
        var dst = Fresh("en"); var before = Snap(dst);
        var e = Assert.Throws<DomainException>(() => Core.ImportJson(dst, """{"app":"wafra","version":2,"state":{"version":3,"tx":[]}}"""));
        Assert.Equal(ErrorCodes.NewerVersion, e.Code);
        Assert.Equal(before, Snap(dst));
    }

    [Fact]
    public async Task SessionDoesNotOverwriteNewerLedger()
    {
        var newer = Fresh("en"); newer.Version = 3;
        var store = new InMemoryWafraStore(newer);
        var session = new WafraSession(store, Core);
        var e = await Assert.ThrowsAsync<DomainException>(() => session.LoadAsync());
        Assert.Equal(ErrorCodes.NewerVersion, e.Code);
        Assert.Equal((3, 1L, 0), ((await store.LoadAsync())!.State.Version, store.Revision, store.Saves));
    }
}

public class W13DuplicateIdTests : TestBase
{
    [Theory]
    [InlineData("tx", 5)] [InlineData("goals", 1)] [InlineData("categories", 3)] [InlineData("recurring", 2)]
    public void DuplicateIdsRejected(string coll, int index)
    {
        var src = Pro(Fresh("en")); Core.LoadDemo(src, T);
        var node = JsonNode.Parse(Core.ExportJson(src))!;
        var arr = node["state"]![coll]!.AsArray();
        arr[index]!["id"] = (string)arr[0]!["id"]!;
        var dst = Fresh("en"); var before = Snap(dst);
        var e = Assert.Throws<DomainException>(() => Core.ImportJson(dst, node.ToJsonString()));
        Assert.Equal((ErrorCodes.Backup, $"{coll}[{index}] duplicate id"), (e.Code, e.Detail));
        Assert.Equal(before, Snap(dst));
    }

    [Fact]
    public void DuplicateMemberIdsRejected()
    {
        var src = Pro(Fresh("en")); Core.LoadDemo(src, T);
        var node = JsonNode.Parse(Core.ExportJson(src))!;
        node["state"]!["settings"]!["members"]![1]!["id"] = "demo_m_omar";
        var e = Assert.Throws<DomainException>(() => Core.MergeHousehold(Fresh("en"), node.ToJsonString()));
        Assert.Equal((ErrorCodes.Backup, "members[1] duplicate id"), (e.Code, e.Detail));
    }
}

public class ProOverrideTests : TestBase
{
    [Fact]
    public void OverrideTrueLiftsEveryLimit()
    {
        var core = new WafraService(Clock, TestVerifier, proOverride: () => true);
        var s = Fresh();
        Assert.False(WafraService.IsPro(s));   // static = code-based only
        Assert.True(core.HasPro(s));
        for (var i = 0; i < 3; i++) core.AddGoal(s, new GoalInput { Name = "G" + i, Target = 10 });
        core.AddWallet(s, new WalletInput { Name = "CliQ", Kind = WalletKind.Ewallet });
        core.AddMember(s, "Sara");
        core.AddAsset(s, new AssetInput { Kind = AssetKind.Property, Name = "Flat", Value = 1 });
        for (var i = 0; i < 4; i++) core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, CatId = "cat_bills", Amount = 1, Freq = RecurrenceFreq.Monthly, Day = 1 });
        for (var i = 0; i < 4; i++) core.AddDebt(s, new DebtInput { Person = "P" + i, Direction = DebtDirection.Lent, Amount = 1 });
        Assert.Equal((3, 3, 2), (s.Goals.Count, s.Wallets.Count, s.Settings.Members.Count));
    }

    [Fact]
    public void OverrideFalseKeepsFreeLimits()
    {
        var core = new WafraService(Clock, TestVerifier, proOverride: () => false);
        var s = Fresh();
        Assert.False(core.HasPro(s));
        core.AddGoal(s, new GoalInput { Name = "A", Target = 10 });
        core.AddGoal(s, new GoalInput { Name = "B", Target = 10 });
        Throws(ErrorCodes.ProRequired, () => core.AddGoal(s, new GoalInput { Name = "C", Target = 10 }));
        core.AddWallet(s, new WalletInput { Name = "Zain" });
        Throws(ErrorCodes.ProRequired, () => core.AddWallet(s, new WalletInput { Name = "CliQ" }));
        // a verified code still unlocks Pro when the override says no
        core.ActivateProAsync(s, TestProCode).GetAwaiter().GetResult();
        Assert.True(core.HasPro(s));
        Assert.NotNull(core.AddGoal(s, new GoalInput { Name = "C", Target = 10 }));
    }

    [Fact]
    public void OverrideIsEvaluatedPerCheck()
    {
        var on = false;
        var core = new WafraService(Clock, null, () => on);
        var s = Fresh();
        core.AddWallet(s, new WalletInput { Name = "W3" });
        Throws(ErrorCodes.ProRequired, () => core.AddWallet(s, new WalletInput { Name = "X" }));
        on = true;
        Assert.NotNull(core.AddWallet(s, new WalletInput { Name = "X" }));
    }
}
