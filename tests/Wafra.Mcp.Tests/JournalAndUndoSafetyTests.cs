using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Wafra.Core;
using Wafra.Mcp;

namespace Wafra.Mcp.Tests;

/// <summary>Review-2 W20 (atomic journal + idempotent retries) and W21 (undo refuses on later changes/dependants).</summary>
public sealed class JournalAndUndoSafetyTests : IDisposable
{
    private static readonly DateOnly T = new(2026, 12, 8);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wafra-mcp-j-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _path;
    private readonly FixedClock _clock = new(T);

    public JournalAndUndoSafetyTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "ledger.json");
        Ledger(write: true).EnsureExists();
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private LedgerStore Ledger(bool write = true, int entries = 500, int results = 50) =>
        new(new WafraMcpOptions { LedgerPath = _path, AllowWrite = write, Lang = "en", Clock = _clock, DeviceId = "mcp-test",
            JournalEntries = entries, JournalResults = results });

    private static JsonElement Data(CallToolResult r)
    {
        Assert.False(r.IsError == true, Output.Text(r));
        return JsonDocument.Parse(((TextContentBlock)r.Content[1]).Text).RootElement;
    }

    private int LiveTx(string note) => WafraService.Live(Ledger(false).Load().Tx).Count(t => t.Note == note);

    /// <summary>A change made by the app (another device) that reaches the ledger file while the MCP journal is kept.</summary>
    private void External(Action<WafraService, WafraState> change)
    {
        var root = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        var state = WafraJson.DeserializeState(root["state"]!.ToJsonString())!;
        state.Settings.DeviceId = "phone-1";
        _clock.Now = _clock.Now.AddSeconds(30);
        change(new WafraService(_clock), state);
        root["state"] = JsonNode.Parse(WafraJson.SerializeState(state));
        File.WriteAllText(_path, root.ToJsonString());
    }

    // ------------------------------------------------------------------ W20

    [Fact]
    public void CrashAfterReplace_BeforeAudit_RestartRetryAndUndo_ExactlyOnePosting()
    {
        var crashing = Ledger();
        crashing.FaultInjector = stage => { if (stage == "after-save") throw new IOException("simulated crash"); };
        var r = new WriteTools(crashing).AddExpense("3.5", "coffee", note: "crash-test", requestId: "req-1");
        Assert.True(r.IsError); // the client never saw the result...
        Assert.Equal(1, LiveTx("crash-test")); // ...but the write and its journal entry were committed together
        Assert.False(File.Exists(_path + ".audit.log"));

        // restart: the audit log is re-derived from the journal
        var restarted = Ledger();
        restarted.EnsureExists();
        Assert.Contains(restarted.ReadAudit(), a => a.Tool == "add_expense" && a.RequestId == "req-1");

        // the client retries with the same requestId: original result, no second posting
        var w = new WriteTools(restarted);
        var retry = Data(w.AddExpense("3.5", "coffee", note: "crash-test", requestId: "req-1"));
        Assert.True(retry.GetProperty("replayed").GetBoolean());
        // and an identical retry without requestId within 10 s is deduped too
        var again = Data(w.AddExpense("3.5", "coffee", note: "crash-test"));
        Assert.True(again.GetProperty("replayed").GetBoolean());
        Assert.Equal(1, LiveTx("crash-test"));

        // undo after the restart still finds the op (journal lives in the ledger file)
        var u = Data(new WriteTools(Ledger()).UndoLastWrite());
        Assert.Equal("add_expense", u.GetProperty("undone").GetProperty("tool").GetString());
        Assert.Equal(0, LiveTx("crash-test"));
        Assert.Single(Ledger(false).Load().Tx, t => t.Note == "crash-test"); // one record (tombstoned), never two
    }

    [Fact]
    public void IdenticalWrites_DedupedWithin10Seconds_ButNotAfter_OrWithNewRequestIds()
    {
        var w = new WriteTools(Ledger());
        var first = Data(w.AddExpense("٣٫٥", "قهوة", note: "dup"));
        var second = Data(w.AddExpense("3.5", "Coffee", note: "dup")); // same typed request: 3.5, cat_coffee, today, "dup"
        Assert.True(second.GetProperty("replayed").GetBoolean());
        Assert.Equal(first.GetProperty("created").GetProperty("id").GetString(), second.GetProperty("created").GetProperty("id").GetString());
        Assert.Equal(1, LiveTx("dup"));

        _clock.Now = _clock.Now.AddSeconds(11);
        Data(w.AddExpense("3.5", "coffee", note: "dup"));
        Assert.Equal(2, LiveTx("dup"));

        Data(w.AddExpense("3.5", "coffee", note: "dup", requestId: "a"));
        Data(w.AddExpense("3.5", "coffee", note: "dup", requestId: "b"));
        Assert.Equal(4, LiveTx("dup"));
    }

    [Fact]
    public void RequestId_ReusedForDifferentArguments_IsRefused()
    {
        var w = new WriteTools(Ledger());
        Data(w.AddExpense("2", "coffee", requestId: "x1"));
        var r = w.AddExpense("9", "coffee", requestId: "x1");
        Assert.True(r.IsError);
        Assert.Contains("already used", Output.Text(r));
    }

    [Fact]
    public void Journal_IsInsideTheLedger_AndTheAppStillImportsIt()
    {
        Data(new WriteTools(Ledger()).AddExpense("1.25", "coffee", note: "j"));
        var json = File.ReadAllText(_path);
        var root = JsonNode.Parse(json)!.AsObject();
        Assert.NotNull(root[LedgerStore.JournalKey]);
        var phone = WafraService.DefaultState("en");
        var res = new WafraService(_clock).ImportJson(phone, json);
        Assert.True(res.Added > 0);
        Assert.Single(phone.Tx, t => t.Note == "j");
    }

    // ------------------------------------------------------------------ W21

    [Fact]
    public void Undo_Refuses_DebtWithRepaymentMadeInTheApp()
    {
        var w = new WriteTools(Ledger());
        var debtId = Data(w.RecordDebt("Ahmad", "lent", "50")).GetProperty("created").GetProperty("id").GetString()!;
        string payId = "";
        External((core, s) => payId = core.PayDebt(s, debtId, 20m).Id);

        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        var msg = Output.Text(r);
        Assert.Contains("Cannot undo record_debt", msg);
        Assert.Contains(payId, msg);
        var s2 = Ledger(false).Load();
        Assert.NotNull(WafraService.Find(s2.Debts, debtId));
        Assert.NotNull(WafraService.Find(s2.DebtPayments, payId)); // the app's repayment is untouched
    }

    [Fact]
    public void Undo_Refuses_BudgetChangedAgainInTheApp()
    {
        var w = new WriteTools(Ledger());
        Data(w.SetBudget("coffee", "40"));
        External((core, s) => core.SetBudget(s, "cat_coffee", 55m));
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("budget is now 55.000", Output.Text(r));
        Assert.Equal(55m, WafraService.GetCategory(Ledger(false).Load(), "cat_coffee")!.Budget);
    }

    [Fact]
    public void Undo_Refuses_TransactionEditedInTheApp()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("4", "coffee")).GetProperty("created").GetProperty("id").GetString()!;
        External((core, s) => core.UpdateTx(s, id, new TxPatch { Note = "edited on phone" }));
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("edited after the MCP wrote it", Output.Text(r));
        Assert.Contains("phone-1", Output.Text(r));
        Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }

    [Fact]
    public void Undo_OwnChain_PayThenDebt_StillWorks()
    {
        var w = new WriteTools(Ledger());
        var debtId = Data(w.RecordDebt("Sami", "borrowed", "30")).GetProperty("created").GetProperty("id").GetString()!;
        Data(w.PayDebt("Sami", "all")); // closes (touches) the debt: its new version is journaled
        Data(w.UndoLastWrite());        // repayment undone, debt reopened (journaled again)
        Data(w.UndoLastWrite());        // the debt itself: versions match, no live repayments
        Assert.Null(WafraService.Find(Ledger(false).Load().Debts, debtId));
    }

    // ------------------------------------------------------------------ review 3

    [Fact]
    public void W37_Fingerprint_KeepsNotesExact_ButCanonicalizesAmounts()
    {
        var w = new WriteTools(Ledger());
        Data(w.AddExpense("2", "coffee", note: "AB C"));
        var r = Data(w.AddExpense("2", "coffee", note: "ABC"));
        Assert.False(r.TryGetProperty("replayed", out _));
        Assert.Equal(1, LiveTx("AB C"));
        Assert.Equal(1, LiveTx("ABC"));

        Data(w.AddExpense("٣٫٥", "coffee", note: "n", date: "2026-12-08"));
        var same = Data(w.AddExpense("3.5", "cat_coffee", note: "n", date: "today"));
        Assert.True(same.GetProperty("replayed").GetBoolean());
        Assert.Equal(1, LiveTx("n"));
        Assert.Equal(WriteTools.Exact("é"), WriteTools.Exact("e\u0301")); // NFC
    }

    [Fact]
    public void W36_KeyWhoseResultWasEvicted_ReplaysWithoutReExecuting()
    {
        var w = new WriteTools(Ledger(entries: 3, results: 1));
        var op0 = Data(w.AddExpense("1", "coffee", note: "n0", requestId: "r0")).GetProperty("op").GetString();
        for (var i = 1; i <= 4; i++) Data(w.AddExpense("1", "coffee", note: "n" + i, requestId: "r" + i));
        var journal = Ledger(false).LoadAll().Journal;
        Assert.DoesNotContain(journal.Entries, e => e.Op == op0); // the full entry is gone...
        Assert.Contains(journal.Requests, k => k.RequestId == "r0"); // ...the compact key is not

        var again = Data(new WriteTools(Ledger(entries: 3, results: 1)).AddExpense("1", "coffee", note: "n0", requestId: "r0"));
        Assert.True(again.GetProperty("replayed").GetBoolean());
        Assert.False(again.GetProperty("resultAvailable").GetBoolean());
        Assert.Equal(op0, again.GetProperty("originalOp").GetString());
        Assert.Equal(1, LiveTx("n0"));
    }

    [Fact]
    public void W36_KeyOlderThanRetention_IsRefused_BeforeAndAfterPruning()
    {
        var w = new WriteTools(Ledger());
        Data(w.AddExpense("1", "coffee", note: "old", requestId: "old-key"));
        Data(w.AddExpense("1", "coffee", note: "old2", requestId: "old-key-2"));
        _clock.Now = _clock.Now.AddDays(181);

        var r1 = w.AddExpense("1", "coffee", note: "old", requestId: "old-key"); // still in the compact set, but too old
        Assert.True(r1.IsError);
        Assert.Contains("err_request_expired", Output.Text(r1));

        Data(w.AddExpense("1", "coffee", note: "fresh", requestId: "new-key")); // this write prunes the old keys to hashes
        var journal = Ledger(false).LoadAll().Journal;
        Assert.DoesNotContain(journal.Requests, k => k.RequestId == "old-key-2");
        Assert.Contains(LedgerStore.KeyHash("old-key-2"), journal.ExpiredKeys);

        var r2 = w.AddExpense("1", "coffee", note: "old2", requestId: "old-key-2");
        Assert.True(r2.IsError);
        Assert.Contains("err_request_expired", Output.Text(r2));
        Assert.Equal(1, LiveTx("old"));
        Assert.Equal(1, LiveTx("old2"));
    }

    [Fact]
    public void W20_AuditAppendFailure_NeverFailsTheCommittedWrite_AndIsRebuiltOnStart()
    {
        var ledger = Ledger();
        File.Delete(ledger.AuditPath);
        Directory.CreateDirectory(ledger.AuditPath); // appending to it now throws
        var err = Console.Error;
        var sw = new StringWriter();
        Console.SetError(sw);
        try
        {
            var r = Data(new WriteTools(ledger).AddExpense("7", "coffee", note: "audit-fail"));
            Assert.False(r.TryGetProperty("replayed", out _));
        }
        finally { Console.SetError(err); }
        Assert.Contains("audit log append failed", sw.ToString());
        Assert.DoesNotContain("7", sw.ToString().Replace("wafra-mcp", "")); // no amounts on stderr
        Assert.Equal(1, LiveTx("audit-fail"));

        Directory.Delete(ledger.AuditPath);
        var restarted = Ledger();
        restarted.EnsureExists();
        Assert.Contains(restarted.ReadAudit(), a => a.Tool == "add_expense");
    }

    [Fact]
    public void W21_Undo_ComparesDeviceToo_NotOnlyUpdatedAt()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("4", "coffee", note: "dev")).GetProperty("created").GetProperty("id").GetString()!;
        // another device wrote the same record with an identical timestamp (LWW tie broken by DeviceId)
        var root = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        var state = WafraJson.DeserializeState(root["state"]!.ToJsonString())!;
        var tx = state.Tx.Single(t => t.Id == id);
        tx.DeviceId = "phone-1"; tx.Note = "same tick, other device";
        root["state"] = JsonNode.Parse(WafraJson.SerializeState(state));
        File.WriteAllText(_path, root.ToJsonString());

        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("phone-1", Output.Text(r));
        Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }
}
