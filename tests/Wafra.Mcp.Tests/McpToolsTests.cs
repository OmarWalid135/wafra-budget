using System.Text.Json;
using ModelContextProtocol.Protocol;
using Wafra.Core;
using Wafra.Mcp;

namespace Wafra.Mcp.Tests;

public sealed class McpToolsTests : IDisposable
{
    private static readonly DateOnly T = new(2026, 12, 8);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wafra-mcp-tests-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _path;
    private readonly WafraState _demo;

    public McpToolsTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "ledger.json");
        var core = new WafraService(new FixedClock(T));
        _demo = WafraService.DefaultState("en");
        core.LoadDemo(_demo, T);
        core.PostDueRecurring(_demo, T);
        File.WriteAllText(_path, core.ExportJson(_demo));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>One clock shared by every "server start" in a test (like the real wall clock across restarts).</summary>
    private readonly FixedClock _clock = new(T);

    private LedgerStore Ledger(bool write = false, string? path = null) =>
        new(new WafraMcpOptions { LedgerPath = path ?? _path, AllowWrite = write, Lang = "en", Clock = _clock, DeviceId = "mcp-test" });

    private static JsonElement Data(CallToolResult r)
    {
        Assert.False(r.IsError == true, Output.Text(r));
        return JsonDocument.Parse(((TextContentBlock)r.Content[1]).Text).RootElement;
    }

    private static decimal Dec(JsonElement e, params string[] path)
    {
        foreach (var p in path) e = e.GetProperty(p);
        return e.GetDecimal();
    }

    // ------------------------------------------------------------------ read tools

    [Fact]
    public void Overview_NetWorthAndSafeToSpend_MatchWafraService()
    {
        var d = Data(new ReadTools(Ledger()).GetOverview());
        Assert.Equal(WafraService.NetWorth(_demo).Total, Dec(d, "netWorth", "total"));
        Assert.Equal(WafraService.SafeToSpendToday(_demo, T), Dec(d, "safeToSpendToday"));
        Assert.Equal("JOD", d.GetProperty("currency").GetString());
        Assert.Equal(3, d.GetProperty("decimals").GetInt32());
        Assert.True(d.GetProperty("briefing").GetArrayLength() > 0);
        Assert.True(d.GetProperty("readOnly").GetBoolean());
    }

    [Fact]
    public void MonthSummary_MatchesCore()
    {
        var m = WafraService.MonthSummary(_demo, T);
        var d = Data(new ReadTools(Ledger()).MonthSummary("2026-12"));
        Assert.Equal(m.Expense, Dec(d, "summary", "expense"));
        Assert.Equal(m.Income, Dec(d, "summary", "income"));
        Assert.Equal(m.ByCategory.Count, d.GetProperty("summary").GetProperty("byCategory").GetArrayLength());
    }

    [Fact]
    public void ListTransactions_FiltersByArabicCategoryName_AndCapsLimit()
    {
        var expected = WafraService.Live(_demo.Tx).Count(t => t.CatId == "cat_coffee");
        Assert.True(expected > 0);
        var d = Data(new ReadTools(Ledger()).ListTransactions(category: "قهوة", limit: 10_000));
        Assert.Equal(expected, d.GetProperty("matched").GetInt32());
        Assert.All(d.GetProperty("transactions").EnumerateArray(), t => Assert.Equal("cat_coffee", t.GetProperty("categoryId").GetString()));

        var all = Data(new ReadTools(Ledger()).ListTransactions(limit: 10_000));
        Assert.True(all.GetProperty("returned").GetInt32() <= 500);
    }

    [Fact]
    public void SpendingInsights_TotalsMatchMonthToDate()
    {
        var d = Data(new ReadTools(Ledger()).SpendingInsights());
        var expected = Money.Sum(WafraService.Live(_demo.Tx).Where(t => t.Type == TxType.Expense && t.Date >= new DateOnly(2026, 12, 1) && t.Date <= T).Select(t => t.Amount), "JOD");
        Assert.Equal(expected, Dec(d, "totalExpense"));
        Assert.True(d.GetProperty("topCategories").GetArrayLength() > 0);
    }

    [Fact]
    public void AllReadTools_Succeed_OnDemoData()
    {
        var r = new ReadTools(Ledger());
        foreach (var res in new[] { r.ListWallets(), r.ListBudgets(), r.ListGoals(), r.ListDebts(), r.ListLoans(), r.ListAssets(), r.ListRecurring(),
                     r.ListCategories(), r.CompareMonths(), r.ExportCsv("2026-12-01", "2026-12-31") })
            Data(res);
        var wallets = Data(r.ListWallets());
        var total = WafraService.ActiveWallets(_demo).Sum(w => WafraService.WalletBalance(_demo, w.Id));
        Assert.Equal(total, Dec(wallets, "total"));
        var assets = Data(r.ListAssets());
        Assert.Equal(WafraService.NetWorth(_demo).Assets, Dec(assets, "total"));
    }

    [Fact]
    public void Resources_AndBadInput_AreReadable()
    {
        var res = new WafraResources(Ledger());
        Assert.Contains("netWorth", res.Overview());
        Assert.Contains("byCategory", res.Month("2026-11"));
        var bad = new ReadTools(Ledger()).MonthSummary("Nov-26x");
        Assert.True(bad.IsError);
        Assert.Contains("yyyy-MM", Output.Text(bad));
    }

    // ------------------------------------------------------------------ write gating

    [Fact]
    public void WriteTools_AreBlocked_WithoutAllowWrite()
    {
        var before = File.ReadAllBytes(_path);
        var w = new WriteTools(Ledger(write: false));
        foreach (var r in new[] { w.AddExpense("3.5", "coffee"), w.AddIncome("100", "salary"), w.AddTransfer("10", "bank", "cash"),
                     w.SetBudget("coffee", "20"), w.UndoLastWrite() })
        {
            Assert.True(r.IsError);
            Assert.Contains("--allow-write", Output.Text(r));
        }
        Assert.Equal(before, File.ReadAllBytes(_path));
        Assert.False(File.Exists(_path + ".audit.log"));
        Assert.Empty(Ledger().ListBackups());
    }

    // ------------------------------------------------------------------ writes

    [Fact]
    public void AddExpense_ArabicAmount_BackupAudit_AndMergeIntoPhoneWithoutDuplicates()
    {
        var ledger = Ledger(write: true);
        var cashBefore = WafraService.WalletBalance(_demo, "w_cash");
        var d = Data(new WriteTools(ledger).AddExpense("٣٫٥", "قهوة", wallet: "كاش", note: "Café"));
        var created = d.GetProperty("created");
        var id = created.GetProperty("id").GetString()!;
        Assert.Equal(3.5m, created.GetProperty("amount").GetDecimal());
        Assert.Equal("cat_coffee", created.GetProperty("categoryId").GetString());
        Assert.Equal("w_cash", created.GetProperty("walletId").GetString());
        Assert.Equal(cashBefore - 3.5m, Dec(d, "walletBalance"));

        // backup + audit
        Assert.Single(ledger.ListBackups());
        var audit = ledger.ReadAudit();
        var line = Assert.Single(audit);
        Assert.Equal("add_expense", line.Tool);
        Assert.Equal(id, Assert.Single(line.Records).Id);
        Assert.DoesNotContain("amount", File.ReadAllText(ledger.AuditPath));
        Assert.DoesNotContain("Café", File.ReadAllText(ledger.AuditPath));

        // the file is a Wafra backup envelope; the phone merges it (Import partner file = MergeHousehold)
        var json = File.ReadAllText(_path);
        Assert.Equal(WafraService.StateVersion, WafraJson.PeekVersion(json));
        Assert.Contains("\"app\": \"wafra\"", json);
        var phoneCore = new WafraService(new FixedClock(T));
        var phone = WafraJson.Clone(_demo);
        var txBefore = phone.Tx.Count;
        var r1 = phoneCore.MergeHousehold(phone, json);
        Assert.True(r1.Added >= 1);
        Assert.Single(phone.Tx, t => t.Id == id);
        Assert.Equal(txBefore + 1, phone.Tx.Count);
        var mine = phone.Tx.Single(t => t.Id == id);
        Assert.Equal("mcp-test", mine.DeviceId);
        // merging the same file again adds nothing
        var r2 = phoneCore.MergeHousehold(phone, json);
        Assert.Equal(0, r2.Added);
        Assert.Equal(txBefore + 1, phone.Tx.Count);
    }

    [Theory]
    [InlineData("٣٫٥", 3.5)]
    [InlineData("3.5 JOD", 3.5)]
    [InlineData("٣٫٥ دينار", 3.5)]
    [InlineData("2.5+1.25", 3.75)]
    [InlineData("1,250", 1250)]
    [InlineData("١٢٫٧٥٠", 12.75)]
    public void Amounts_AcceptArabicDigitsUnitsAndExpressions(string text, double expected)
    {
        Assert.Equal((decimal)expected, Resolve.Amount(_demo, text));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("abc")]
    [InlineData("1.2345")]
    public void Amounts_Invalid_AreRejected(string text)
    {
        Assert.ThrowsAny<Exception>(() => Resolve.Amount(_demo, text));
    }

    [Theory]
    [InlineData("coffee", "cat_coffee")]
    [InlineData("القهوة", "cat_coffee")]
    [InlineData("taxi", "cat_transport")]
    [InlineData("بنزين", "cat_transport")]
    [InlineData("شاورما", "cat_fastfood")]
    [InlineData("Grocerys", "cat_groceries")]
    [InlineData("food", "cat_food")]
    [InlineData("cat_rent", "cat_rent")]
    public void Categories_ResolveFromArabicEnglishAndSynonyms(string q, string id)
    {
        Assert.Equal(id, Resolve.Category(_demo, q, TxType.Expense).Id);
    }

    [Fact]
    public void AddExpense_UnknownCategory_ReturnsReadableError_AndDoesNotSave()
    {
        var before = File.ReadAllBytes(_path);
        var r = new WriteTools(Ledger(write: true)).AddExpense("5", "spaceships");
        Assert.True(r.IsError);
        Assert.Contains("Unknown category", Output.Text(r));
        Assert.Equal(before, File.ReadAllBytes(_path));

        var bad = new WriteTools(Ledger(write: true)).AddExpense("0", "coffee");
        Assert.True(bad.IsError);
        Assert.Contains("err_amount", Output.Text(bad));
    }

    [Fact]
    public void Undo_RemovesTheLastMcpRecord_AndRestoresBudget()
    {
        var ledger = Ledger(write: true);
        var w = new WriteTools(ledger);
        var id = Data(w.AddExpense("2.5+1.25", "coffee")).GetProperty("created").GetProperty("id").GetString()!;
        var prevBudget = WafraService.GetCategory(_demo, "cat_coffee")!.Budget;
        Data(w.SetBudget("قهوة", "40"));
        Assert.Equal(40m, WafraService.GetCategory(ledger.Load(), "cat_coffee")!.Budget);

        var u1 = Data(w.UndoLastWrite());
        Assert.Equal("set_budget", u1.GetProperty("undone").GetProperty("tool").GetString());
        Assert.Equal(prevBudget, WafraService.GetCategory(ledger.Load(), "cat_coffee")!.Budget);

        var u2 = Data(w.UndoLastWrite());
        Assert.Equal("add_expense", u2.GetProperty("undone").GetProperty("tool").GetString());
        var tx = ledger.Load().Tx.Single(t => t.Id == id);
        Assert.True(tx.Deleted);
        Assert.Equal("mcp-test", tx.DeviceId);

        var u3 = w.UndoLastWrite();
        Assert.True(u3.IsError);
        Assert.Contains("Nothing to undo", Output.Text(u3));

        // the tombstone propagates to the phone on merge
        var phone = WafraJson.Clone(_demo);
        new WafraService(new FixedClock(T)).MergeHousehold(phone, File.ReadAllText(_path));
        Assert.True(phone.Tx.Single(t => t.Id == id).Deleted);
    }

    [Fact]
    public void Transfer_And_GoalContribution_WithUndo()
    {
        var ledger = Ledger(write: true);
        var w = new WriteTools(ledger);
        var tr = Data(w.AddTransfer("20", "Arab Bank", "cash"));
        Assert.Equal(WafraService.WalletBalance(_demo, "w_cash") + 20m, Dec(tr, "toWalletBalance"));

        var goal = WafraService.ActiveGoals(_demo).First();
        var saved = WafraService.GoalSaved(_demo, goal.Id);
        var g = Data(w.ContributeToGoal(goal.Name, "15"));
        Assert.Equal(saved + 15m, Dec(g, "goal", "saved"));

        Data(w.UndoLastWrite()); // goal deposit
        Assert.Equal(saved, WafraService.GoalSaved(ledger.Load(), goal.Id));
    }

    [Fact]
    public void Debt_RecordPayUndo_ReopensDebt()
    {
        var p = Path.Combine(_dir, "fresh.json");
        var ledger = Ledger(write: true, path: p);
        ledger.EnsureExists();
        var w = new WriteTools(ledger);
        var debt = Data(w.RecordDebt("Khaled", "سلّفت", "30", dueDate: "2026-12-20"));
        var debtId = debt.GetProperty("created").GetProperty("id").GetString()!;
        Assert.Equal("owedToMe", debt.GetProperty("created").GetProperty("meaning").GetString());
        Assert.Equal(30m, Dec(debt, "owedToMe"));

        Assert.True(w.PayDebt("Khaled", "40").IsError); // overpay → err_overpay
        var pay = Data(w.PayDebt("khaled", "all"));
        Assert.True(pay.GetProperty("debt").GetProperty("closed").GetBoolean());

        Data(w.UndoLastWrite()); // the repayment → debt reopens
        var s = ledger.Load();
        Assert.False(WafraService.Find(s.Debts, debtId)!.Closed);
        Assert.Equal(30m, WafraService.DebtOutstanding(s, debtId));

        Data(w.UndoLastWrite()); // the debt itself
        Assert.Null(WafraService.Find(ledger.Load().Debts, debtId));
    }

    // ------------------------------------------------------------------ ledger lifecycle

    [Fact]
    public void MissingLedger_IsCreatedOnlyWithAllowWrite()
    {
        var p = Path.Combine(_dir, "new", "wafra.json");
        Assert.Throws<FileNotFoundException>(() => Ledger(write: false, path: p).EnsureExists());
        Assert.False(File.Exists(p));
        var l = Ledger(write: true, path: p);
        l.EnsureExists();
        Assert.True(File.Exists(p));
        var s = l.Load();
        Assert.Equal("JOD", s.Settings.Currency);
        Assert.Contains(s.Categories, c => c.Id == "cat_coffee");
        Data(new WriteTools(l).AddExpense("١", "coffee"));
    }

    [Fact]
    public void Backups_KeepOnlyTheLastTen()
    {
        for (var i = 0; i < 13; i++)
        {
            Data(new WriteTools(Ledger(write: true)).AddExpense("1", "coffee", requestId: "req-" + i));
            Thread.Sleep(3);
        }
        Assert.Equal(10, Ledger().ListBackups().Count);
        Assert.Equal(13, Ledger().ReadAudit().Count);
    }

    [Fact]
    public void Cli_ParsesArguments()
    {
        var o = Cli.Parse(new[] { "--ledger", "x.json", "--allow-write", "--lang", "EN" });
        Assert.Equal("x.json", o.LedgerPath);
        Assert.True(o.AllowWrite);
        Assert.Equal("en", o.Lang);
        Assert.False(Cli.Parse(new[] { "--ledger=y.json" }).AllowWrite);
        Assert.Throws<ArgumentException>(() => Cli.Parse(Array.Empty<string>()));
        Assert.Throws<ArgumentException>(() => Cli.Parse(new[] { "--ledger", "a", "--lang", "fr" }));
        Assert.StartsWith("mcp-", LedgerStore.MachineDeviceId());
        Assert.Equal(LedgerStore.MachineDeviceId(), LedgerStore.MachineDeviceId());
    }
}
