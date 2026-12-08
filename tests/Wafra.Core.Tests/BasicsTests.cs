using Wafra.Core;

namespace Wafra.Core.Tests;

public class DatesAndIdsTests : TestBase
{
    [Fact] public void UidUnique() => Assert.Equal(2000, Enumerable.Range(0, 2000).Select(_ => WafraService.Uid()).Distinct().Count());
    [Fact] public void AddDaysAcrossYear() => Assert.Equal(D("2027-01-01"), D("2026-12-31").AddDays(1));
    [Fact] public void AddDaysLeap() => Assert.Equal(D("2028-02-29"), D("2028-02-28").AddDays(1));
    [Fact] public void AddMonthsClampsJan31() => Assert.Equal(D("2026-02-28"), IsoDate.AddMonthsClamped(D("2026-01-31"), 1));
    [Fact] public void AddMonthsClampsLeap() => Assert.Equal(D("2028-02-29"), IsoDate.AddMonthsClamped(D("2028-01-31"), 1));
    [Fact] public void AddMonthsNegative() => Assert.Equal(D("2026-02-28"), IsoDate.AddMonthsClamped(D("2026-03-31"), -1));
    [Fact] public void AddMonthsOverYear() => Assert.Equal(D("2028-01-15"), IsoDate.AddMonthsClamped(D("2026-11-15"), 14));
    [Fact] public void MonthRangeLeapFeb() => Assert.Equal((D("2028-02-01"), D("2028-02-29")), IsoDate.MonthRange(D("2028-02-10")));
    [Theory]
    [InlineData("2026-02-30")] [InlineData("2026-13-01")] [InlineData("26-1-1")] [InlineData("")] [InlineData("2026-1-01")]
    public void InvalidDateRejected(string s) => Throws(ErrorCodes.Date, () => IsoDate.Parse(s));
    [Fact] public void LocalDateOfStamp()
    {
        Assert.Equal(D("2026-06-08"), IsoDate.LocalDateOfStamp(IsoDate.LocalNoonStamp(D("2026-06-08"))));
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$", IsoDate.LocalNoonStamp(T));
    }
}

public class MoneyTests : TestBase
{
    [Fact] public void JodRounds3() => Assert.Equal(1.001m, Money.Round(1.0005m, "JOD"));
    [Fact] public void UsdRounds2() => Assert.Equal(1.01m, Money.Round(1.005m, "USD"));
    [Fact] public void Kwd3() => Assert.Equal(2.346m, Money.Round(2.3456m, "KWD"));
    [Theory]
    [InlineData("EGP", 2)] [InlineData("USD", 2)] [InlineData("JOD", 3)] [InlineData("BHD", 3)] [InlineData("OMR", 3)] [InlineData("kwd", 3)]
    public void Decimals(string cur, int d) => Assert.Equal(d, Money.Decimals(cur));
    [Fact] public void ToMinor() { Assert.Equal(1500, Money.ToMinor(1.5m, "JOD")); Assert.Equal(150, Money.ToMinor(1.5m, "USD")); }
    [Fact] public void FromMinor() => Assert.Equal(0.3m, Money.FromMinor(300, "JOD"));
    [Fact] public void SumExact() => Assert.Equal(0.3m, Money.Sum(new[] { 0.1m, 0.2m }, "JOD"));
    [Fact] public void SumArabic() => Assert.Equal(0.3m, Money.Sum(new[] { WafraService.ParseAmount("٠٫١٠٠"), WafraService.ParseAmount("٠٫٢٠٠") }, "JOD"));
    [Theory]
    [InlineData("١٢٣٫٤٥٦", "JOD", "123.456")]
    [InlineData("۱۲٫۵", "JOD", "12.5")]
    [InlineData("١٬٢٣٤٫٥", "JOD", "1234.5")]
    [InlineData("1,234.50", "USD", "1234.5")]
    [InlineData("2.500", "USD", "2.5")]
    [InlineData(" 12 ", "JOD", "12")]
    [InlineData("12.", "JOD", "12")]
    [InlineData(".5", "JOD", "0.5")]
    public void ParseAmountOk(string input, string cur, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), WafraService.ParseAmount(input, cur));
    [Theory]
    [InlineData("1.2345", "JOD")] [InlineData("1.234", "USD")] [InlineData("1,5", "JOD")] [InlineData("12a", "JOD")]
    [InlineData("-5", "JOD")] [InlineData("2000000000", "JOD")] [InlineData("", "JOD")] [InlineData("1.2.3", "JOD")]
    public void ParseAmountRejects(string input, string cur) => Throws(ErrorCodes.Amount, () => WafraService.ParseAmount(input, cur));
    [Fact] public void ParseNumericRounds() => Assert.Equal(1m, WafraService.ParseAmount(1.0004m, "JOD"));
    [Fact] public void Normalize() => Assert.Equal("2.5", Money.Round(2.500m, "JOD").ToString(System.Globalization.CultureInfo.InvariantCulture));
}

public class EvalExprTests
{
    [Theory]
    [InlineData("3.5+2.25", "5.75")] [InlineData("12×3", "36")] [InlineData("2+3×4", "14")] [InlineData("10−4÷2", "8")]
    [InlineData("10-4-3", "3")] [InlineData("8/4/2", "1")] [InlineData("0.1+0.2", "0.3")] [InlineData("٣٫٥ + ٢", "5.5")]
    [InlineData("-2+5", "3")] [InlineData("(2+3)*4", "20")] [InlineData("1,000+1", "1001")] [InlineData("1/3", "0.333333333333")]
    [InlineData("2*-3", "-6")] [InlineData("10–3", "7")]
    public void Evaluates(string expr, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), WafraService.EvalExpr(expr));
    [Theory]
    [InlineData("")] [InlineData("3+")] [InlineData("2**3")] [InlineData("1/0")] [InlineData("abc")] [InlineData("2;alert(1)")]
    [InlineData("1..2")] [InlineData("(1+2")] [InlineData("process.exit()")] [InlineData(null)]
    public void Rejects(string? expr)
    {
        var e = Assert.Throws<DomainException>(() => WafraService.EvalExpr(expr));
        Assert.Equal(ErrorCodes.Expr, e.Code);
    }
}

public class StateTests : TestBase
{
    [Fact]
    public void DefaultState()
    {
        var s = WafraService.DefaultState("ar");
        Assert.Equal(2, s.Version);
        Assert.Equal("ar", s.Settings.Lang);
        Assert.Equal("JOD", s.Settings.Currency);
        Assert.Equal(new[] { "w_cash", "w_bank" }, s.Wallets.Select(w => w.Id));
        var food = WafraService.GetCategory(s, "cat_food")!;
        Assert.Equal("Food", food.Name.En);
        Assert.Matches("[\u0600-\u06FF]", food.Name.Ar);
        Assert.Equal(CategoryKind.Monthly, WafraService.GetCategory(s, "cat_rent")!.Kind);
        Assert.Equal(CategoryKind.Daily, WafraService.GetCategory(s, "cat_coffee")!.Kind);
        Assert.All(new[] { "cat_fastfood", "cat_groceries", "cat_loan", "cat_subs", "cat_salary", "cat_side", "cat_gift" },
            id => Assert.NotNull(WafraService.GetCategory(s, id)));
        Assert.False(string.IsNullOrEmpty(s.Settings.DeviceId));
        Assert.NotEqual(s.Settings.DeviceId, WafraService.DefaultState("ar").Settings.DeviceId);
    }

    internal const string V1Json = """
    { "version": 1, "settings": { "lang": "en", "currency": "JOD", "proCode": "", "onboarded": true },
      "categories": [{ "id": "cat_food", "type": "expense", "name": { "en": "Food", "ar": "طعام" }, "icon": "🍔", "budget": 100, "archived": false },
        { "id": "cat_salary", "type": "income", "name": { "en": "Salary", "ar": "الراتب" }, "icon": "💼", "budget": 0, "archived": false }],
      "tx": [{ "id": "t1", "type": "expense", "amount": 5, "catId": "cat_food", "note": "", "date": "2026-11-02", "created": "2026-11-02T08:00:00.000Z" }],
      "recurring": [{ "id": "r1", "type": "income", "amount": 650, "catId": "cat_salary", "note": "", "freq": "monthly", "day": 1, "nextDate": "2026-12-01", "active": true }],
      "goals": [], "goalTx": [] }
    """;

    [Fact]
    public void MigrateV1()
    {
        var m1 = WafraService.Migrate(WafraJson.DeserializeState(V1Json));
        Assert.Equal(2, m1.Version);
        Assert.Equal("w_cash", m1.Tx[0].WalletId);
        Assert.Single(m1.Settings.Members);
        Assert.NotNull(m1.Debts); Assert.NotNull(m1.Assets); Assert.NotNull(m1.Loans); Assert.NotNull(m1.DebtPayments);
        Assert.Equal(100m, WafraService.GetCategory(m1, "cat_food")!.Budget);
        Assert.NotNull(WafraService.GetCategory(m1, "cat_coffee"));
        Assert.Equal(CategoryKind.Daily, WafraService.GetCategory(m1, "cat_food")!.Kind);
        Assert.Equal(RecurringKind.Tx, m1.Recurring[0].Kind);
        Assert.Null(m1.Recurring[0].RemainingCount);
        var snap = Snap(m1);
        Assert.Equal(snap, Snap(WafraService.Migrate(m1)));
    }

    [Fact] public void MigrateNullGivesDefault() => Assert.Equal(22, WafraService.Migrate(null).Categories.Count);
}

public class TxTests : TestBase
{
    [Fact]
    public void AddTxBasicsAndIdempotency()
    {
        var s = Fresh();
        var t = Core.AddTx(s, new TxInput { Id = "x1", Type = TxType.Expense, Amount = WafraService.ParseAmount("2.750"), CatId = "cat_food", Date = D("2026-12-01") })!;
        Assert.Equal(2.75m, t.Amount);
        Assert.Equal("w_cash", t.WalletId);
        Assert.Equal("m_me", t.MemberId);
        Assert.Null(Core.AddTx(s, new TxInput { Id = "x1", Type = TxType.Expense, Amount = 9, CatId = "cat_food" }));
        Assert.Single(s.Tx);
        Assert.Equal(T, Core.AddTx(s, new TxInput { Type = TxType.Expense, Amount = 1, CatId = "cat_food" })!.Date);
    }

    [Fact]
    public void AddTxValidation()
    {
        var s = Fresh();
        Throws(ErrorCodes.Amount, () => Core.AddTx(s, new TxInput { Type = TxType.Expense, Amount = 0, CatId = "cat_food" }));
        Throws(ErrorCodes.Amount, () => Core.AddTx(s, new TxInput { Type = TxType.Expense, Amount = -1, CatId = "cat_food" }));
        Throws(ErrorCodes.Category, () => Core.AddTx(s, new TxInput { Type = TxType.Expense, Amount = 1, CatId = "nope" }));
        Throws(ErrorCodes.Category, () => Core.AddTx(s, new TxInput { Type = TxType.Expense, Amount = 1, CatId = "cat_salary" }));
        Throws(ErrorCodes.Type, () => Core.AddTx(s, new TxInput { Type = (TxType)42, Amount = 1, CatId = "cat_food" }));
        Throws(ErrorCodes.Wallet, () => Core.AddTx(s, new TxInput { Type = TxType.Expense, Amount = 1, CatId = "cat_food", WalletId = "w_x" }));
        Throws(ErrorCodes.Member, () => Core.AddTx(s, new TxInput { Type = TxType.Expense, Amount = 1, CatId = "cat_food", MemberId = "m_x" }));
        Assert.Empty(s.Tx);
        Assert.Equal(1m, Exp(s, "cat_food", 1.0004m, "2026-12-01").Amount);
        var su = Fresh(); su.Settings.Currency = "USD";
        Assert.Equal(1.01m, Exp(su, "cat_food", 1.006m, "2026-12-01").Amount);
        Assert.Equal(200, Exp(s, "cat_food", 1, "2026-12-01", note: new string('x', 300)).Note!.Length);
    }

    [Fact]
    public void UpdateAndDeleteTx()
    {
        var s = Fresh();
        Core.AddTx(s, new TxInput { Id = "x1", Type = TxType.Expense, Amount = 2.75m, CatId = "cat_food", Date = D("2026-12-01") });
        Core.UpdateTx(s, "x1", new TxPatch { Amount = 3, Note = "lunch", WalletId = "w_bank" });
        Assert.Equal((3m, "lunch", "w_bank"), (s.Tx[0].Amount, s.Tx[0].Note, s.Tx[0].WalletId));
        Throws(ErrorCodes.Category, () => Core.UpdateTx(s, "x1", new TxPatch { CatId = "cat_salary" }));
        Assert.Equal("cat_food", s.Tx[0].CatId);
        Throws(ErrorCodes.Type, () => Core.UpdateTx(s, "x1", new TxPatch { Type = TxType.Transfer }));
        Throws(ErrorCodes.NotFound, () => Core.UpdateTx(s, "zzz", new TxPatch { Amount = 1 }));
        Assert.True(Core.DeleteTx(s, "x1"));
        Assert.False(Core.DeleteTx(s, "x1"));
        Throws(ErrorCodes.NotFound, () => Core.UpdateTx(s, "x1", new TxPatch { Amount = 1 }));
    }
}

public class WalletTests : TestBase
{
    [Fact]
    public void WalletBalancesEveryMovementType()
    {
        var s = Fresh();
        Core.AddWallet(s, new WalletInput { Name = "Zain", Kind = WalletKind.Ewallet }); // 3rd wallet is free
        Throws(ErrorCodes.ProRequired, () => Core.AddWallet(s, new WalletInput { Name = "CliQ", Kind = WalletKind.Ewallet }));
        Pro(s);
        var cliq = Core.AddWallet(s, new WalletInput { Name = "CliQ", Kind = WalletKind.Ewallet, OpeningBalance = 10 });
        Assert.Equal("📱", cliq.Icon);
        Throws(ErrorCodes.Wallet, () => Core.AddWallet(s, new WalletInput { Name = "X", Kind = (WalletKind)9 }));
        Throws(ErrorCodes.Wallet, () => Core.AddWallet(s, new WalletInput { Name = "  " }));
        Core.UpdateWallet(s, cliq.Id, new WalletPatch { Name = "CliQ wallet" });
        Assert.Equal("CliQ wallet", WafraService.GetWallet(s, cliq.Id)!.Name);
        Core.UpdateWallet(s, "w_bank", new WalletPatch { OpeningBalance = 1000 });
        Inc(s, "cat_salary", 500, "2026-12-01", "w_bank");
        Exp(s, "cat_groceries", 120.5m, "2026-12-02", "w_bank");
        Core.AddTransfer(s, new TransferInput { FromWalletId = "w_bank", ToWalletId = "w_cash", Amount = 100, Date = D("2026-12-03") });
        Core.AddTransfer(s, new TransferInput { FromWalletId = "w_cash", ToWalletId = cliq.Id, Amount = 20, Date = D("2026-12-03") });
        var gl = Core.AddGoal(s, new GoalInput { Name = "Laptop", Target = 600 });
        Core.Contribute(s, gl.Id, 50, D("2026-12-04"), "w_bank");
        Core.Contribute(s, gl.Id, -10, D("2026-12-05"), "w_bank");
        var dl = Core.AddDebt(s, new DebtInput { Person = "Ahmad", Direction = DebtDirection.Lent, Amount = 40, Date = D("2026-12-05"), WalletId = "w_cash" });
        Core.PayDebt(s, dl.Id, 15, D("2026-12-06"), "w_cash");
        var db = Core.AddDebt(s, new DebtInput { Person = "Khaled", Direction = DebtDirection.Borrowed, Amount = 30, Date = D("2026-12-05"), WalletId = "w_bank" });
        Core.PayDebt(s, db.Id, 10, D("2026-12-07"));
        Assert.Equal(1259.5m, WafraService.WalletBalance(s, "w_bank"));
        Assert.Equal(55m, WafraService.WalletBalance(s, "w_cash"));
        Assert.Equal(30m, WafraService.WalletBalance(s, cliq.Id));
        Assert.Equal(1379.5m, WafraService.WalletBalance(s, "w_bank", D("2026-12-02")));
        Throws(ErrorCodes.Wallet, () => Core.AddTransfer(s, new TransferInput { FromWalletId = "w_cash", ToWalletId = "w_cash", Amount = 1 }));
        Throws(ErrorCodes.Wallet, () => WafraService.WalletBalance(s, "nope"));
        var ms = WafraService.MonthSummary(s, D("2026-12-10"));
        Assert.Equal((500m, 120.5m), (ms.Income, ms.Expense));
        Core.ArchiveWallet(s, cliq.Id);
        Assert.True(WafraService.FindAny(s.Wallets, cliq.Id)!.Archived);
        var s1 = Fresh(); Core.ArchiveWallet(s1, "w_bank");
        Throws(ErrorCodes.Wallet, () => Core.ArchiveWallet(s1, "w_cash"));
    }

    [Fact]
    public void TransferViaAddTxAndIdempotent()
    {
        var s = Fresh();
        var t = Core.AddTx(s, new TxInput { Id = "tr1", Type = TxType.Transfer, WalletId = "w_bank", ToWalletId = "w_cash", Amount = 5 })!;
        Assert.Null(t.CatId);
        Assert.Null(Core.AddTransfer(s, new TransferInput { Id = "tr1", FromWalletId = "w_bank", ToWalletId = "w_cash", Amount = 5 }));
        Assert.Equal(-5m, WafraService.WalletBalance(s, "w_bank"));
        Core.UpdateTx(s, "tr1", new TxPatch { ToWalletId = "w_cash", Amount = 7 });
        Assert.Equal(7m, WafraService.WalletBalance(s, "w_cash"));
        Throws(ErrorCodes.Wallet, () => Core.UpdateTx(s, "tr1", new TxPatch { ToWalletId = "w_bank" }));
    }

    [Fact]
    public void ChecklistFigures()
    {
        var s = Fresh();
        Inc(s, "cat_salary", 100, "2026-12-01");
        Exp(s, "cat_food", 20, "2026-12-02");
        var g = Core.AddGoal(s, new GoalInput { Name = "Savings", Target = 1000 });
        Core.Contribute(s, g.Id, 10, D("2026-12-03"), "w_cash");
        var nw = WafraService.NetWorth(s, D("2026-12-31"));
        Assert.Equal((20m, 10m, 70m, 80m), (WafraService.MonthSummary(s, D("2026-12-01")).Expense, nw.Goals, nw.Wallets, nw.Total));
        Core.DeleteTx(s, s.Tx[1].Id);
        Assert.Equal(100m, WafraService.NetWorth(s, D("2026-12-31")).Total);
    }
}

public class MemberTests : TestBase
{
    [Fact]
    public void Members()
    {
        var s = Fresh();
        var sara = Core.AddMember(s, "Sara"); // partner is free (2 members)
        Throws(ErrorCodes.ProRequired, () => Core.AddMember(s, "Ali"));
        Pro(s);
        Throws(ErrorCodes.Member, () => Core.AddMember(s, "  "));
        Core.RenameMember(s, sara.Id, "Sara A.");
        Assert.Equal("Sara A.", sara.Name);
        Throws(ErrorCodes.NotFound, () => Core.RenameMember(s, "nope", "x"));
        Throws(ErrorCodes.Member, () => Core.SetCurrentMember(s, "nope"));
        Core.SetCurrentMember(s, sara.Id);
        Assert.Equal(sara.Id, Exp(s, "cat_coffee", 5, "2026-12-01").MemberId);
    }
}

public class SummaryTests : TestBase
{
    private (WafraState s, string sara) Build()
    {
        var s = Pro(Fresh());
        var sara = Core.AddMember(s, "Sara").Id;
        Core.SetBudget(s, "cat_food", 100);
        Core.SetBudget(s, "cat_rent", 250);
        Exp(s, "cat_rent", 250, "2026-12-02", member: "m_me");
        Exp(s, "cat_food", 30, "2026-12-03", member: sara);
        Exp(s, "cat_coffee", 0.1m, "2026-12-03", member: sara);
        Exp(s, "cat_coffee", 0.2m, "2026-12-04", member: sara);
        Inc(s, "cat_salary", 650, "2026-12-01");
        Exp(s, "cat_food", 99, "2026-11-30");
        return (s, sara);
    }

    [Fact]
    public void MonthSummary()
    {
        var (s, sara) = Build();
        var ms = WafraService.MonthSummary(s, D("2026-12-15"));
        Assert.Equal((650m, 280.3m, 369.7m), (ms.Income, ms.Expense, ms.Net));
        Assert.Equal(new[] { "cat_rent", "cat_food", "cat_coffee" }, ms.ByCategory.Select(b => b.CatId));
        Assert.Equal(30m, ms.ByCategory[1].Pct);
        Assert.Null(ms.ByCategory[2].Pct);
        Assert.Equal((350m, 69.7m), (ms.TotalBudget, ms.BudgetLeft));
        Assert.Equal((30.3m, 250m), (ms.Daily.Spent, ms.Monthly.Spent));
        Assert.Equal(new[] { new MemberSpend("m_me", 250), new MemberSpend(sara, 30.3m) }, ms.ByMember);
        Throws(ErrorCodes.Category, () => Core.SetBudget(s, "cat_salary", 5));
    }

    [Fact]
    public void SafeToSpend()
    {
        var (s, _) = Build();
        Assert.Equal(3.168m, WafraService.SafeToSpendToday(s, D("2026-12-10")));
        Exp(s, "cat_shopping", 500, "2026-12-05");
        Assert.Equal(0m, WafraService.SafeToSpendToday(s, D("2026-12-10")));
        var sn = Fresh();
        Inc(sn, "cat_salary", 310, "2026-12-01");
        Exp(sn, "cat_food", 10, "2026-12-01");
        Assert.Equal(10m, WafraService.SafeToSpendToday(sn, D("2026-12-02")));
        Exp(sn, "cat_food", 400, "2026-12-02");
        Assert.Equal(0m, WafraService.SafeToSpendToday(sn, D("2026-12-02")));
    }

    [Fact]
    public void QuickPicks()
    {
        var s = Fresh();
        foreach (var (cat, amt, date) in new (string, decimal, string)[] { ("cat_coffee", 1.5m, "2026-12-01"), ("cat_coffee", 1.5m, "2026-12-02"),
            ("cat_coffee", 1.5m, "2026-12-03"), ("cat_food", 3, "2026-12-01"), ("cat_food", 3, "2026-12-05"), ("cat_transport", 2, "2026-12-02"),
            ("cat_transport", 2, "2026-12-07"), ("cat_shopping", 20, "2026-12-06"), ("cat_health", 5, "2026-09-01"), ("cat_health", 5, "2026-09-02") })
            Exp(s, cat, amt, date);
        Core.AddTransfer(s, new TransferInput { FromWalletId = "w_bank", ToWalletId = "w_cash", Amount = 50, Date = T });
        var qp = Core.QuickPicks(s, 6, T);
        Assert.Equal(new[] { "cat_coffee", "cat_transport", "cat_food", "cat_shopping" }, qp.Select(q => q.CatId));
        Assert.Equal(new QuickPick(TxType.Expense, "cat_coffee", 1.5m), qp[0]);
        Assert.Equal(2, Core.QuickPicks(s, 2, T).Count);
        Assert.Equal(4, Core.QuickPicks(s).Count);
    }
}
