using System.Text.Json.Nodes;
using Wafra.Core;

namespace Wafra.Core.Tests;

public class BackupTests : TestBase
{
    private static string Fixture => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "js-demo-backup.json"));

    private (WafraState src, string backup) Demo()
    {
        var src = Fresh("en");
        Core.LoadDemo(src, T);
        return (src, Core.ExportJson(src));
    }

    [Fact]
    public void ExportImportRoundTrip()
    {
        var (src, backup) = Demo();
        var parsed = JsonNode.Parse(backup)!;
        Assert.Equal(("wafra", 2), ((string)parsed["app"]!, (int)parsed["version"]!));
        Assert.Equal("2026-12-08", (string)parsed["state"]!["settings"]!["goldPricesUpdated"]!);
        Assert.Equal(81.8m, (decimal)parsed["state"]!["settings"]!["goldPrices"]!["21"]!);
        Assert.Equal("expense", (string)parsed["state"]!["categories"]![0]!["type"]!);
        var dst = Fresh("en");
        Assert.True(Core.ImportJson(dst, backup).Added > 0);
        var counts = (dst.Tx.Count, dst.Goals.Count, dst.GoalTx.Count, dst.Recurring.Count, dst.Debts.Count, dst.Assets.Count, dst.Loans.Count);
        Core.ImportJson(dst, backup);
        Assert.Equal(counts, (dst.Tx.Count, dst.Goals.Count, dst.GoalTx.Count, dst.Recurring.Count, dst.Debts.Count, dst.Assets.Count, dst.Loans.Count));
        Assert.Equal(WafraService.NetWorth(src, T), WafraService.NetWorth(dst, T));
        Assert.All(src.Wallets, w => Assert.Equal(WafraService.WalletBalance(src, w.Id), WafraService.WalletBalance(dst, w.Id)));
        Assert.Equal(src.Goals.Select(g => Core.GoalProgress(src, g.Id, T).Saved), dst.Goals.Select(g => Core.GoalProgress(dst, g.Id, T).Saved));
        Assert.Empty(Core.PostDueRecurring(dst, T));
    }

    [Fact]
    public void ImportValidationAllOrNothing()
    {
        var (_, backup) = Demo();
        var target = Fresh("en"); Exp(target, "cat_food", 3, "2026-12-01");
        var before = Snap(target);
        JsonNode Dmg() => JsonNode.Parse(backup)!;
        var d1 = Dmg(); var txs = d1["state"]!["tx"]!.AsArray(); txs[txs.Count - 1]!["amount"] = "abc";
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, d1.ToJsonString()));
        Assert.Equal(before, Snap(target));
        var d2 = Dmg(); d2["state"]!["tx"]![0]!["catId"] = "cat_missing";
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, d2.ToJsonString()));
        var d3 = Dmg(); d3["state"]!["debts"] = "oops";
        Throws(ErrorCodes.Backup, () => Core.MergeHousehold(target, d3.ToJsonString()));
        var d4 = Dmg(); d4["state"]!["tx"]![0]!["date"] = "2026-02-30";
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, d4.ToJsonString()));
        var d5 = Dmg(); d5["state"]!["goalTx"]![0]!["goalId"] = "nope";
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, d5.ToJsonString()));
        var d6 = Dmg(); d6["state"]!["recurring"]![0]!["day"] = 40;
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, d6.ToJsonString()));
        var d7 = Dmg(); d7["state"]!["assets"]![0]!["karat"] = 22;
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, d7.ToJsonString()));
        var d8 = Dmg(); d8["state"]!["tx"]!.AsArray().Add(null);
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, d8.ToJsonString()));
        var d9 = Dmg(); d9["state"]!["settings"]!["members"]![0]!["id"] = "";
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, d9.ToJsonString()));
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, "{not json"));
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, """{"app":"other","version":2,"state":{}}"""));
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, """{"app":"wafra","version":9,"state":{}}"""));
        Throws(ErrorCodes.Backup, () => Core.ImportJson(target, """{"app":"wafra","version":2,"state":[]}"""));
        Assert.Equal(before, Snap(target));
        var usd = Fresh("en"); usd.Settings.Currency = "USD"; Exp(usd, "cat_food", 1, "2026-12-01");
        Throws(ErrorCodes.Currency, () => Core.ImportJson(usd, backup));
    }

    [Fact]
    public void ImportV1Backup()
    {
        var tv = Fresh("en");
        Core.ImportJson(tv, "{\"app\":\"wafra\",\"version\":1,\"exported\":\"2026-11-30T10:00:00.000Z\",\"state\":" + StateTests.V1Json + "}");
        Assert.Equal((1, "w_cash", RecurringKind.Tx), (tv.Tx.Count, tv.Tx[0].WalletId, tv.Recurring[0].Kind));
        Assert.Equal(100m, WafraService.GetCategory(tv, "cat_food")!.Budget);
        Assert.NotNull(WafraService.GetCategory(tv, "cat_coffee"));
    }

    [Fact]
    public void ImportAdoptsCurrencyOnlyIntoEmptyLedgerAndNeverGrantsPro()
    {
        var src = Pro(Fresh("en")); WafraService.SetCurrency(src, "USD");
        Exp(src, "cat_food", 1.25m, "2026-12-01");
        var file = Core.ExportJson(src);
        Assert.DoesNotContain(TestProCode, file);                            // W12: exports carry no entitlement
        var dst = Fresh("en");
        Core.ImportJson(dst, file);
        Assert.Equal("USD", dst.Settings.Currency);
        Assert.False(WafraService.IsPro(dst));
        Assert.Equal("", dst.Settings.ProCode);
        Assert.NotEqual(src.Settings.DeviceId, dst.Settings.DeviceId);
        // a hand-edited file that does carry a (valid!) code still grants nothing, on restore or household merge
        var node = JsonNode.Parse(file)!; node["state"]!["settings"]!["proCode"] = IssueCode("GIFT");
        var d2 = Fresh("en"); Core.ImportJson(d2, node.ToJsonString());
        var d3 = Fresh("en"); Core.MergeHousehold(d3, node.ToJsonString());
        Assert.False(WafraService.IsPro(d2)); Assert.Equal("", d2.Settings.ProCode);
        Assert.False(WafraService.IsPro(d3)); Assert.Equal("", d3.Settings.ProCode);
    }

    // Fixture: node -e "var C=require('./app/core.js');var s=C.defaultState('en');C.loadDemo(s,'2026-12-08');
    //   require('fs').writeFileSync('tests/Wafra.Core.Tests/Fixtures/js-demo-backup.json',C.exportJSON(s));"
    [Fact]
    public void ImportsJsPrototypeBackup()
    {
        var dst = Fresh("en");
        var res = Core.ImportJson(dst, Fixture);
        Assert.True(res.Added > 150);
        Assert.Equal(167, dst.Tx.Count);
        Assert.Equal(new NetWorth(1848.9m, 62454m, 670m, 50m, 20m, 6300m, 58702.9m), WafraService.NetWorth(dst, T));
        Assert.Equal(246.85m, WafraService.WalletBalance(dst, "w_cash", T));
        Assert.Equal(1550.65m, WafraService.WalletBalance(dst, "w_bank", T));
        Assert.Equal(51.4m, WafraService.WalletBalance(dst, "demo_w_cliq", T));
        Assert.Equal(new[] { "Omar", "Sara" }, dst.Settings.Members.Where(m => m.Id.StartsWith("demo")).Select(m => m.Name));
        Assert.Equal("Wedding gold", dst.Assets.Single(a => a.Kind == AssetKind.Gold).Name);
        Assert.Empty(Core.PostDueRecurring(dst, T));
        Assert.All(dst.Tx, t => Assert.Equal(DateTimeOffset.MinValue, t.UpdatedAt));
        Assert.All(dst.Tx, t => Assert.False(t.Deleted));
        Assert.Equal(res.Added, Core.ImportJson(Fresh("en"), Fixture).Added);
        var again = Core.ImportJson(dst, Fixture);
        Assert.Equal(0, again.Added);
        Assert.Equal(167, dst.Tx.Count);
        // and household-merge of a JS file is also accepted and idempotent
        Assert.Equal(0, Core.MergeHousehold(dst, Fixture).Added);
    }

    [Fact]
    public void HouseholdMerge()
    {
        var omar = Pro(Fresh("en")); var sara = Pro(Fresh("en"));
        var saraMember = Core.AddMember(sara, "Sara");
        Core.SetCurrentMember(sara, saraMember.Id);
        Core.ActivateProAsync(sara, IssueCode("SARA")).GetAwaiter().GetResult();
        Exp(sara, "cat_groceries", 12.5m, "2026-12-05");
        var shared = Core.AddRecurring(sara, new RecurringInput { Type = TxType.Expense, Amount = 250, CatId = "cat_rent", Freq = RecurrenceFreq.Monthly, Day = 2, RemainingCount = 10 }, D("2026-10-01"));
        Core.PostDueRecurring(sara, T);
        Exp(omar, "cat_coffee", 3, "2026-12-06");
        var file = Core.ExportJson(sara);
        var omarPro = omar.Settings.ProCode;
        Core.MergeHousehold(omar, file);
        Core.MergeHousehold(omar, file);
        Assert.Equal(5, omar.Tx.Count);
        Assert.Contains(WafraService.MonthSummary(omar, T).ByMember, b => b.MemberId == saraMember.Id && b.Spent == 262.5m);
        Assert.Equal(omarPro, omar.Settings.ProCode);
        Core.PostDueRecurring(omar, D("2027-01-03"));
        var omarRec = omar.Recurring.Single(r => r.Id == shared.Id);
        var ahead = (omarRec.NextDate, omarRec.RemainingCount);
        Core.MergeHousehold(omar, file);
        omarRec = omar.Recurring.Single(r => r.Id == shared.Id);
        Assert.Equal(ahead, (omarRec.NextDate, omarRec.RemainingCount));
        Core.MergeHousehold(sara, Core.ExportJson(omar));
        Assert.Equal(sara.Tx.Count, omar.Tx.Count);
        Assert.Equal(WafraService.NetWorth(sara, T), WafraService.NetWorth(omar, T));
    }
}

public class CsvTests : TestBase
{
    [Fact]
    public void Csv()
    {
        var s = Fresh("en");
        Exp(s, "cat_food", 2.5m, "2026-12-02", note: "Falafel, hummus \"big\"");
        Core.AddTx(s, new TxInput { Type = TxType.Income, Amount = 650, CatId = "cat_salary", Date = D("2026-12-01"), Note = "=cmd()" });
        Exp(s, "cat_food", 1, "2026-11-30");
        Core.AddTransfer(s, new TransferInput { FromWalletId = "w_bank", ToWalletId = "w_cash", Amount = 10, Date = D("2026-12-03"), Note = "-x" });
        var csv = WafraService.ToCsv(s, D("2026-12-01"), D("2026-12-31")).Split("\r\n");
        Assert.Equal("date,type,category,amount,note", csv[0]);
        Assert.Equal("2026-12-01,income,Salary,650.000,'=cmd()", csv[1]);
        Assert.Equal("2026-12-02,expense,Food,2.500,\"Falafel, hummus \"\"big\"\"\"", csv[2]);
        Assert.Equal("2026-12-03,transfer,Bank → Cash,10.000,'-x", csv[3]);
        Assert.Equal(5, csv.Length);
        Assert.Equal(5, WafraService.ToCsv(s).Split("\r\n").Length - 1 + 0 * 1);
        Assert.Equal("@", "@"); // keep shape simple
        Assert.StartsWith("'@", WafraService.ToCsv(WithNote("@SUM(A1)")).Split("\r\n")[1].Split(',')[4]);
    }

    private WafraState WithNote(string note) { var s = Fresh("en"); Exp(s, "cat_food", 1, "2026-12-01", note: note); return s; }
}

/// <summary>
/// Golden values computed from the JS reference (same machine TZ, Asia/Amman):
/// node -e "var C=require('./app/core.js');var s=C.defaultState('en');C.loadDemo(s,'2026-12-08');
///   console.log(JSON.stringify(C.netWorth(s,'2026-12-08')), s.tx.length, s.goalTx.length,
///   JSON.stringify(s.wallets.map(w=>[w.id,C.walletBalance(s,w.id,'2026-12-08')])), JSON.stringify(C.monthSummary(s,'2026-11-15')),
///   C.safeToSpendToday(s,'2026-12-08'), JSON.stringify(C.todayBriefing(s,'2026-12-08','en').map(b=>b.titleKey+':'+b.severity)),
///   JSON.stringify(s.goals.map(g=>C.goalProgress(s,g.id,'2026-12-08'))), C.loanRemaining(s,'demo_loan_car'))"
/// </summary>
public class DemoGoldenTests : TestBase
{
    private WafraState Demo(string lang = "en", string today = "2026-12-08")
    {
        var s = Fresh(lang);
        Core.LoadDemo(s, D(today));
        return s;
    }

    [Theory] [InlineData("en")] [InlineData("ar")]
    public void NetWorthEqualsJs(string lang) =>
        Assert.Equal(new NetWorth(1848.9m, 62454m, 670m, 50m, 20m, 6300m, 58702.9m), WafraService.NetWorth(Demo(lang), T));

    [Fact]
    public void NetWorthOtherDateEqualsJs()
    {
        var s = Demo("en", "2027-03-31");
        Assert.Equal(58635.35m, WafraService.NetWorth(s, D("2027-03-31")).Total);
        Assert.Equal(1781.35m, WafraService.NetWorth(s, D("2027-03-31")).Wallets);
        Assert.Equal(175, s.Tx.Count);
    }

    [Fact]
    public void FiguresEqualJs()
    {
        var s = Demo();
        Assert.Equal((167, 7), (s.Tx.Count, s.GoalTx.Count));
        Assert.Equal(new[] { 246.85m, 1550.65m, 51.4m }, s.Wallets.Select(w => WafraService.WalletBalance(s, w.Id, T)));
        var ms = WafraService.MonthSummary(s, D("2026-11-15"));
        Assert.Equal((1130m, 855.7m, 274.3m, 875m, 19.3m, 366.8m, 488.9m), (ms.Income, ms.Expense, ms.Net, ms.TotalBudget, ms.BudgetLeft, ms.Daily.Spent, ms.Monthly.Spent));
        Assert.Equal(new[] { "cat_rent", "cat_loan", "cat_groceries", "cat_shopping", "cat_bills", "cat_fastfood", "cat_transport", "cat_coffee",
            "cat_family", "cat_entertainment", "cat_health", "cat_subs" }, ms.ByCategory.Select(b => b.CatId));
        Assert.Equal(new decimal?[] { 100, 100, 98.8m, 197.1m, 88.2m, 115.6m, 68.4m, 95, 58.7m, 46.8m, 59.7m, 60 }, ms.ByCategory.Select(b => b.Pct));
        Assert.Equal(new[] { new MemberSpend("demo_m_omar", 620.4m), new MemberSpend("demo_m_sara", 235.3m) }, ms.ByMember);
        Assert.Equal(14.35m, WafraService.SafeToSpendToday(s, T));
        Assert.Equal(new[] { "brief_debt_lent_overdue:high", "brief_bill_soon:med", "brief_goal_behind:med", "brief_posted:low", "brief_safe:low" },
            Core.TodayBriefing(s, T, "en").Select(b => b.TitleKey + ":" + b.SeverityKey));
        var gp = s.Goals.Select(g => Core.GoalProgress(s, g.Id, T)).ToList();
        Assert.Equal(new GoalProgress(120, 600, 20, 480, 2, 240, GoalStatus.Behind, 313.846m, 0), gp[0]);
        Assert.Equal(new GoalProgress(400, 3500, 11.4m, 3100, 24, 129.167m, GoalStatus.OnTrack, 297.872m, 0), gp[1]);
        Assert.Equal(new GoalProgress(150, 2000, 7.5m, 1850, null, null, GoalStatus.NoDeadline, null, 0), gp[2]);
        Assert.Equal(6300m, WafraService.LoanRemaining(s, "demo_loan_car"));
    }

    [Fact]
    public void QuickPicksEqualJs()
    {
        Clock.Step = TimeSpan.Zero; // JS stamps the whole demo within the same millisecond
        var s = Demo();
        Assert.Equal(new[] { ("cat_coffee", 0.9m), ("cat_coffee", 1.5m), ("cat_coffee", 0.8m), ("cat_coffee", 1.9m), ("cat_coffee", 1m), ("cat_transport", 1.65m) },
            Core.QuickPicks(s, 6, T).Select(q => (q.CatId, q.Amount)));
    }

    [Fact]
    public void DemoRules()
    {
        var demo = Demo("ar");
        var ids = demo.Tx.Select(x => x.Id).ToList();
        var counts = Core.LoadDemo(demo, T);
        Assert.Equal(ids, demo.Tx.Select(x => x.Id));
        Assert.All(counts.Values, v => Assert.Equal(0, v));
        Assert.Equal(new[] { "عمر", "سارة" }, demo.Settings.Members.Select(m => m.Name));
        Assert.Equal(new[] { WalletKind.Bank, WalletKind.Cash, WalletKind.Ewallet }, demo.Wallets.Select(w => w.Kind).OrderBy(k => k.ToString()));
        Assert.All(demo.Tx, x => Assert.InRange(x.Date, D("2026-10-01"), T));
        Assert.Equal(6, demo.Tx.Count(x => x.CatId == "cat_salary"));
        Assert.Contains(demo.Tx, x => x.CatId == "cat_rent" && x.Amount == 250);
        Assert.Contains(demo.Tx, x => x.CatId == "cat_fastfood");
        var car = demo.Loans[0];
        Assert.Equal((180m, 48), (car.MonthlyPayment, car.TotalMonths));
        Assert.InRange(WafraService.LoanRemaining(demo, car.Id), 1, 180 * 48 - 1);
        var ds = Core.DebtsSummary(demo, T);
        Assert.Equal((50m, 20m, 1), (ds.OwedToMe, ds.IOwe, ds.Overdue.Count));
        var gold = demo.Assets.Single(a => a.Kind == AssetKind.Gold);
        Assert.Equal((30m, 21), (gold.Grams!.Value, gold.Karat!.Value));
        Assert.Equal(60000m, WafraService.AssetValue(demo, demo.Assets.Single(a => a.Kind == AssetKind.Property)));
        Assert.Equal(GoalStatus.Behind, Core.GoalProgress(demo, demo.Goals.Single(g => g.Target == 600).Id, T).Status);
        Assert.True(WafraService.GoalSaved(demo, demo.Goals.Single(g => g.AutoMonthly == 50).Id) >= 100);
        Assert.Equal(3, demo.Goals.Count);
        Assert.All(demo.Wallets, w => Assert.True(WafraService.WalletBalance(demo, w.Id) >= 0));
        var nw = WafraService.NetWorth(demo, T);
        Assert.Equal(nw.Total, nw.Wallets + nw.Assets + nw.Goals + nw.Receivables - nw.Payables - nw.Loans);
        Assert.Equal(demo.Wallets.Sum(w => WafraService.WalletBalance(demo, w.Id, T)), nw.Wallets);
        Assert.Equal(Money.Round(30 * demo.Settings.GoldPrices[21] + 60000, "JOD"), nw.Assets);
        var br = Core.TodayBriefing(demo, T, "ar");
        Assert.Equal(5, br.Count);
        Assert.Contains(br, b => b.Kind == BriefingKind.Debt);
        Assert.DoesNotContain(br, b => b.Kind == BriefingKind.Budget && WafraService.GetCategory(demo, (string)b.Params["catId"]!)!.Kind == CategoryKind.Monthly && (decimal)b.Params["pct"]! <= 100);
    }

    [Fact]
    public void DemoTxIdsAndAmountsEqualJsFixture()
    {
        var s = Demo("en");
        var js = Fresh("en");
        Core.ImportJson(js, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "js-demo-backup.json")));
        Assert.Equal(js.Tx.Select(t => (t.Id, t.Amount, t.CatId, t.Date, t.MemberId, t.Note)), s.Tx.Select(t => (t.Id, t.Amount, t.CatId, t.Date, t.MemberId, t.Note)));
    }
}
