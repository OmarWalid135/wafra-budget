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

    // ------------------------------------------------------------------ review 4

    /// <summary>
    /// A ledger exactly as Wafra.Mcp at a28497f wrote it: a keyed add_expense committed with its journal entry, where the requestId and
    /// the (lossy) fingerprint live only inside "entries"; no "requests"/"expiredKeys", no "device" on records.
    /// </summary>
    private (string Op, string TxId) WritePriorFormatLedger(string requestId, string note)
    {
        var core = new WafraService(_clock);
        var root = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        var state = WafraJson.DeserializeState(root["state"]!.ToJsonString())!;
        state.Settings.DeviceId = "mcp-test";
        var tx = core.AddTx(state, new TxInput { Type = TxType.Expense, Amount = 3.5m, CatId = "cat_coffee", Note = note })!;
        const string op = "0f1e2d3c4b5a69788796a5b4c3d2e1f0";
        var ts = IsoDate.Stamp(_clock.Now);
        var rec = new JsonObject { ["kind"] = "tx", ["id"] = tx.Id, ["version"] = tx.UpdatedAt.UtcTicks };
        var legacy = new JsonObject
        {
            ["version"] = 1,
            ["entries"] = new JsonArray(new JsonObject
            {
                ["op"] = op, ["tool"] = "add_expense", ["ts"] = ts, ["requestId"] = requestId,
                ["fingerprint"] = WriteTools.LegacyFingerprint("add_expense", new string?[] { "3.5", "coffee", null, null, null, note }),
                ["records"] = new JsonArray(rec.DeepClone()), ["touched"] = new JsonArray(rec.DeepClone()),
                ["result"] = new JsonObject { ["summary"] = "Recorded expense 3.500 JOD for Coffee.", ["data"] = new JsonObject { ["op"] = op,
                    ["created"] = JsonNode.Parse(Output.ToJson(Views.Tx(state, tx, "en"))) } },
            }),
        };
        var file = JsonNode.Parse(core.ExportJson(state))!.AsObject();
        file[LedgerStore.JournalKey] = legacy;
        File.WriteAllText(_path, file.ToJsonString());
        return (op, tx.Id);
    }

    [Fact]
    public void W39_UpgradeFromPriorFormat_KeyedRetryNeverReExecutes()
    {
        var (op, txId) = WritePriorFormatLedger("legacy-1", "Old note");
        Assert.DoesNotContain("\"requests\"", File.ReadAllText(_path));

        var w = new WriteTools(Ledger());
        // same request → replay of the original op, no second posting
        var same = Data(w.AddExpense("3.5", "coffee", note: "Old note", requestId: "legacy-1"));
        Assert.True(same.GetProperty("replayed").GetBoolean());
        Assert.Equal(op, same.GetProperty("originalOp").GetString());
        Assert.Equal(1, LiveTx("Old note"));

        // different arguments under the old key → refused, original op id returned, nothing executed
        var diff = w.AddExpense("9", "coffee", note: "Something else", requestId: "legacy-1");
        Assert.True(diff.IsError);
        Assert.Contains(op, Output.Text(diff));
        Assert.Equal(0, LiveTx("Something else"));

        // the next commit persists the backfilled receipt; undo of the legacy op still works (no device recorded)
        Data(w.AddExpense("1", "coffee", note: "after upgrade", requestId: "new-1"));
        var j = Ledger(false).LoadAll().Journal;
        Assert.Contains(j.Requests, k => k.RequestId == "legacy-1" && k.Legacy && k.Op == op);
        Data(w.UndoLastWrite()); // "after upgrade"
        Data(w.UndoLastWrite()); // the legacy write
        Assert.True(WafraService.FindAny(Ledger(false).Load().Tx, txId)!.Deleted);
        // and the key still never re-executes
        Assert.True(Data(w.AddExpense("3.5", "coffee", note: "Old note", requestId: "legacy-1")).GetProperty("replayed").GetBoolean());
        Assert.Single(Ledger(false).Load().Tx, t => t.Note == "Old note");
    }

    [Fact]
    public void W41_OmittedDefaults_ThenSameDefaultsNamed_IsTheSameRequest()
    {
        var w = new WriteTools(Ledger());
        var first = Data(w.AddExpense("2", "coffee", note: "w41"));
        Assert.Equal("w_cash", first.GetProperty("created").GetProperty("walletId").GetString());
        var named = Data(w.AddExpense("2", "coffee", wallet: "Cash", member: "me", note: "w41"));
        Assert.True(named.GetProperty("replayed").GetBoolean());
        Assert.Equal(1, LiveTx("w41"));

        var other = Data(w.AddExpense("2", "coffee", wallet: "bank", note: "w41")); // a genuinely different wallet still posts
        Assert.False(other.TryGetProperty("replayed", out _));
        Assert.Equal(2, LiveTx("w41"));
    }

    [Fact]
    public void W21_BudgetChangedAwayAndBackInTheApp_IsNotUndone()
    {
        var w = new WriteTools(Ledger());
        Data(w.SetBudget("coffee", "40"));
        External((core, s) => { core.SetBudget(s, "cat_coffee", 55m); core.SetBudget(s, "cat_coffee", 40m); });
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("edited after the MCP wrote it", Output.Text(r));
        Assert.Equal(40m, WafraService.GetCategory(Ledger(false).Load(), "cat_coffee")!.Budget);
    }

    // ------------------------------------------------------------------ review 5 (W21, legacy versions without a device)

    /// <summary>Rewrites one record in the ledger file directly (keeps UpdatedAt unless told otherwise): an equal-timestamp sync edit.</summary>
    private void Tamper(Action<WafraState> change)
    {
        var root = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        var state = WafraJson.DeserializeState(root["state"]!.ToJsonString())!;
        change(state);
        root["state"] = JsonNode.Parse(WafraJson.SerializeState(state));
        File.WriteAllText(_path, root.ToJsonString());
    }

    [Fact]
    public void W21_Legacy_EqualTimestampEditByAnotherDevice_IsRefused()
    {
        var (op, txId) = WritePriorFormatLedger("legacy-2", "Legacy coffee");
        Tamper(s => { var t = s.Tx.Single(x => x.Id == txId); t.DeviceId = "phone-1"; t.Note = "phone won the tie"; });
        var r = new WriteTools(Ledger()).UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("predates device tracking", Output.Text(r));
        Assert.Contains("reverse it by hand", Output.Text(r));
        Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, txId)!.Deleted);
    }

    [Fact]
    public void W21_Legacy_OwnDeviceSameTicksButDifferentField_IsRefused()
    {
        var (_, txId) = WritePriorFormatLedger("legacy-3", "Legacy coffee");
        Tamper(s => s.Tx.Single(x => x.Id == txId).Amount = 4.5m); // same ticks, same (own) device, changed amount
        var r = new WriteTools(Ledger()).UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("differs from what the MCP wrote: amount", Output.Text(r));
    }

    [Fact]
    public void W21_Legacy_ResultNoLongerStored_IsRefused()
    {
        WritePriorFormatLedger("legacy-4", "Legacy coffee");
        var root = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        root[LedgerStore.JournalKey]!["entries"]![0]!.AsObject().Remove("result");
        File.WriteAllText(_path, root.ToJsonString());
        var r = new WriteTools(Ledger()).UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("no longer stored", Output.Text(r));
    }

    [Fact]
    public void W21_Legacy_BudgetWithEqualTimestampOtherDevice_IsRefused()
    {
        WritePriorFormatBudget();

        // untouched legacy budget: provably the MCP's own write → undo allowed
        var probe = Path.Combine(_dir, "copy.json");
        File.Copy(_path, probe);
        Data(new WriteTools(new LedgerStore(new WafraMcpOptions { LedgerPath = probe, AllowWrite = true, Lang = "en", Clock = _clock, DeviceId = "mcp-test" })).UndoLastWrite());

        // phone set 55 and back to 40 in the same tick → device differs → refused
        Tamper(s => s.Categories.Single(x => x.Id == "cat_coffee").DeviceId = "phone-1");
        var r = new WriteTools(Ledger()).UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("predates device tracking", Output.Text(r));
        Assert.Equal(40m, WafraService.GetCategory(Ledger(false).Load(), "cat_coffee")!.Budget);
    }

    /// <summary>A prior-format ledger whose last MCP op is a set_budget (cat_coffee → 40) without a recorded device.</summary>
    private void WritePriorFormatBudget()
    {
        var core = new WafraService(_clock);
        var root = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        var state = WafraJson.DeserializeState(root["state"]!.ToJsonString())!;
        state.Settings.DeviceId = "mcp-test";
        var c = core.SetBudget(state, "cat_coffee", 40m);
        var rec = new JsonObject { ["kind"] = "categoryBudget", ["id"] = c.Id, ["version"] = c.UpdatedAt.UtcTicks };
        var file = JsonNode.Parse(core.ExportJson(state))!.AsObject();
        file[LedgerStore.JournalKey] = new JsonObject
        {
            ["version"] = 1,
            ["entries"] = new JsonArray(new JsonObject
            {
                ["op"] = "aa11", ["tool"] = "set_budget", ["ts"] = IsoDate.Stamp(_clock.Now), ["fingerprint"] = "x",
                ["records"] = new JsonArray(rec.DeepClone()), ["touched"] = new JsonArray(rec.DeepClone()), ["prev"] = 0, ["set"] = 40,
                ["result"] = new JsonObject { ["summary"] = "s", ["data"] = new JsonObject { ["category"] = JsonNode.Parse(Output.ToJson(Views.Category(c))) } },
            }),
        };
        File.WriteAllText(_path, file.ToJsonString());
    }

    // ------------------------------------------------------------------ review 6 (W21: every persisted field)

    [Fact]
    public void W21_Legacy_SameTickSameDevice_DifferingOnlyInSource_IsRefused()
    {
        var (_, txId) = WritePriorFormatLedger("legacy-src", "Legacy coffee");
        Tamper(s => s.Tx.Single(x => x.Id == txId).Source = TxSources.Sms);
        var r = new WriteTools(Ledger()).UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("differs from what the MCP wrote: source", Output.Text(r));
    }

    /// <summary>Persisted properties of an entity (what WafraJson writes), minus identity/sync metadata. A new field shows up here automatically.</summary>
    private static List<System.Reflection.PropertyInfo> PersistedProps(Type t) => t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
        .Where(p => p.CanWrite && p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), true).Length == 0
            && p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonExtensionDataAttribute), true).Length == 0
            && !WriteTools.SyncKeys.Contains(JsonNamingPolicy.CamelCase.ConvertName(p.Name)))
        .ToList();

    /// <summary>A different value of the same type. Unknown types FAIL so a future field can't be skipped silently.</summary>
    private static object? Different(Type t, object? v)
    {
        var u = Nullable.GetUnderlyingType(t) ?? t;
        if (u == typeof(string)) return (v as string ?? "") + "x";
        if (u == typeof(decimal)) return ((decimal?)v ?? 0m) + 1m;
        if (u == typeof(int)) return ((int?)v ?? 0) + 1;
        if (u == typeof(bool)) return !((bool?)v ?? false);
        if (u == typeof(DateOnly)) return ((DateOnly?)v ?? T).AddDays(1);
        if (u.IsEnum)
        {
            var all = Enum.GetValues(u).Cast<object>().ToList();
            return all[(v is null ? 0 : all.IndexOf(v) + 1) % all.Count];
        }
        if (u == typeof(LocalizedText)) { var l = v as LocalizedText ?? new(); return new LocalizedText((l.En ?? "") + "x", (l.Ar ?? "") + "x"); }
        Assert.Fail($"No test mutation for persisted field type {t}: extend Different() so the new field is covered by the undo guard.");
        return null;
    }

    /// <summary>The field names listed after "differs from what the MCP wrote:" in an undo refusal.</summary>
    private static List<string> DiffFields(string msg)
    {
        var m = System.Text.RegularExpressions.Regex.Match(msg, @"differs from what the MCP wrote: ([^)]*)\)");
        Assert.True(m.Success, msg);
        return m.Groups[1].Value.Split(", ").ToList();
    }

    [Fact]
    public void W21_Legacy_EveryPersistedTxField_IsCompared()
    {
        var props = PersistedProps(typeof(Tx));
        Assert.Contains(props, p => p.Name == "Source");
        Assert.Contains(props, p => p.Name == "CaptureId");
        Assert.Contains(props, p => p.Name == "Occurrence");
        foreach (var prop in props)
        {
            var (_, txId) = WritePriorFormatLedger("legacy-" + prop.Name, "Legacy " + prop.Name);
            Tamper(s => { var t = s.Tx.Single(x => x.Id == txId); prop.SetValue(t, Different(prop.PropertyType, prop.GetValue(t))); });
            var r = new WriteTools(Ledger()).UndoLastWrite();
            Assert.True(r.IsError, $"undo passed although {prop.Name} changed");
            Assert.Contains(JsonNamingPolicy.CamelCase.ConvertName(prop.Name), DiffFields(Output.Text(r)));
            Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, txId)!.Deleted);
        }
        // control: untouched → undo allowed
        var (_, ok) = WritePriorFormatLedger("legacy-ok", "Legacy ok");
        Data(new WriteTools(Ledger()).UndoLastWrite());
        Assert.True(WafraService.FindAny(Ledger(false).Load().Tx, ok)!.Deleted);
    }

    [Fact]
    public void W21_Legacy_EveryPersistedCategoryField_IsCompared()
    {
        foreach (var prop in PersistedProps(typeof(Category)))
        {
            File.Delete(_path);
            Ledger().EnsureExists();
            WritePriorFormatBudget();
            Tamper(s => { var c = s.Categories.Single(x => x.Id == "cat_coffee"); prop.SetValue(c, Different(prop.PropertyType, prop.GetValue(c))); });
            var r = new WriteTools(Ledger()).UndoLastWrite();
            Assert.True(r.IsError, $"undo passed although {prop.Name} changed");
            Assert.Contains(JsonNamingPolicy.CamelCase.ConvertName(prop.Name), DiffFields(Output.Text(r)));
        }
    }

    // ------------------------------------------------------------------ review 8 (W52: content hash, Core's third LWW key)

    /// <summary>Removes the post-write content hash from every journaled version (a journal written before review 8).</summary>
    private void StripJournalHashes()
    {
        var root = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        foreach (var e in root[LedgerStore.JournalKey]!["entries"]!.AsArray())
            foreach (var list in new[] { "records", "touched" })
                foreach (var rec in e![list]!.AsArray()) rec!.AsObject().Remove("hash");
        File.WriteAllText(_path, root.ToJsonString());
    }

    [Fact]
    public void W52_MergeWithSameIdTicksDevice_ButDifferentAmount_IsNotUndone()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("5", "coffee", note: "w52")).GetProperty("created").GetProperty("id").GetString()!;
        Assert.NotNull(Ledger(false).LoadAll().Journal.Entries.Last().Records.Single().Hash);
        // a merge (Core W45: higher ContentHash wins on an exact (UpdatedAt, DeviceId) tie) replaced the content under the same version
        Tamper(s => s.Tx.Single(x => x.Id == id).Amount = 7m);
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("different content than the MCP wrote", Output.Text(r));
        var tx = WafraService.FindAny(Ledger(false).Load().Tx, id)!;
        Assert.False(tx.Deleted);
        Assert.Equal(7m, tx.Amount);
    }

    [Fact]
    public void W52_UntouchedRecord_UndoWorks()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("5", "coffee", note: "w52 ok")).GetProperty("created").GetProperty("id").GetString()!;
        Data(w.UndoLastWrite());
        Assert.True(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }

    [Fact]
    public void W52_PreHashEntry_GoesThroughTheRebuildComparison()
    {
        var w = new WriteTools(Ledger());
        // untouched pre-hash entry → rebuild matches → undo allowed
        var ok = Data(w.AddExpense("5", "coffee", note: "prehash ok")).GetProperty("created").GetProperty("id").GetString()!;
        StripJournalHashes();
        Data(w.UndoLastWrite());
        Assert.True(WafraService.FindAny(Ledger(false).Load().Tx, ok)!.Deleted);

        // pre-hash entry whose content changed under the same id/ticks/device → rebuild differs → refused, naming the field
        var id = Data(w.AddExpense("5", "coffee", note: "prehash changed")).GetProperty("created").GetProperty("id").GetString()!;
        StripJournalHashes();
        Tamper(s => s.Tx.Single(x => x.Id == id).Amount = 7m);
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("content-hash tracking", Output.Text(r));
        Assert.Contains("amount", DiffFields(Output.Text(r)));
        Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }

    // ------------------------------------------------------------------ review 10 (W55: hash schema)

    /// <summary>Rewrites the journal like f7a8885 wrote it: no hashSchema, and each record's hash replaced by
    /// <paramref name="digest"/>(the record's current ledger state) — the GENUINE schema-1 digest by default.</summary>
    private void MakeF7a8885StyleJournal(Func<SyncEntity, string>? digest = null, int? schema = null)
    {
        digest ??= LegacyContentHashV1.Hash;
        var state = Ledger(false).Load();
        var root = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        foreach (var e in root[LedgerStore.JournalKey]!["entries"]!.AsArray())
            foreach (var list in new[] { "records", "touched" })
                foreach (var rec in e![list]!.AsArray())
                {
                    var o = rec!.AsObject();
                    o.Remove("hashSchema");
                    if (schema is int sc) o["hashSchema"] = sc;
                    var ent = LedgerStore.Entity(state, o["kind"]!.GetValue<string>(), o["id"]!.GetValue<string>());
                    if (ent is not null) o["hash"] = digest(ent);
                }
        File.WriteAllText(_path, root.ToJsonString());
    }

    [Fact]
    public void W55_NewEntriesRecordTheCurrentHashSchema()
    {
        var w = new WriteTools(Ledger());
        Data(w.AddExpense("5", "coffee", note: "schema"));
        var rec = Ledger(false).LoadAll().Journal.Entries.Last().Records.Single();
        Assert.NotNull(rec.Hash);
        Assert.Equal(LedgerStore.CurrentHashSchema, rec.HashSchema);
        Assert.Contains("\"hashSchema\":" + LedgerStore.CurrentHashSchema, File.ReadAllText(_path).Replace(" ", ""));
    }

    [Fact]
    public void W55_W57_GenuineSchema1DigestWithoutSchema_UntouchedRecord_UndoWorks()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("5", "coffee", note: "f7a8885 ok")).GetProperty("created").GetProperty("id").GetString()!;
        MakeF7a8885StyleJournal();
        var rec = Ledger(false).LoadAll().Journal.Entries.Last().Records.Single();
        Assert.Null(rec.HashSchema);
        var tx = WafraService.FindAny(Ledger(false).Load().Tx, id)!;
        Assert.NotEqual(WafraService.ContentHash(tx), rec.Hash); // the 9bace74b-vs-333d8423 situation: schema 2 never matches
        Assert.Equal(LegacyContentHashV1.Hash(tx), rec.Hash);
        Data(w.UndoLastWrite());
        Assert.True(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }

    [Fact]
    public void W55_GenuineSchema1DigestWithoutSchema_EditedRecord_IsRefused()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("5", "coffee", note: "f7a8885 edited")).GetProperty("created").GetProperty("id").GetString()!;
        MakeF7a8885StyleJournal();
        Tamper(s => s.Tx.Single(x => x.Id == id).Note = "changed later");
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("content-hash tracking", Output.Text(r));
        Assert.Contains("no longer matches the digest", Output.Text(r));
        Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }

    [Fact]
    public void W57_Schema1Port_IsPinnedToTheHistoricalDigest()
    {
        // the exact sample and literals of f7a8885's Review8Tests (also computed independently with Node crypto there)
        var sample = new Tx
        {
            Id = "rec_r1_2026-12-09", Type = TxType.Income, Amount = 3.50m, CatId = "cat_freelance", WalletId = "w_bank", MemberId = "m_me",
            Note = "دفعة \"تصميم\" <logo> & co\\ 💚\n", Date = new DateOnly(2026, 12, 10), Occurrence = new DateOnly(2026, 12, 9),
            RecurringId = "r1", Source = TxSources.Manual, UpdatedAt = new DateTimeOffset(2026, 12, 9, 10, 0, 1, TimeSpan.Zero), DeviceId = "reconcile",
        };
        Assert.Equal("{\"amount\":3.5,\"catId\":\"cat_freelance\",\"date\":\"2026-12-10\",\"id\":\"rec_r1_2026-12-09\",\"memberId\":\"m_me\","
            + "\"note\":\"دفعة \\\"تصميم\\\" <logo> & co\\\\ 💚\\u000a\",\"occurrence\":\"2026-12-09\",\"recurringId\":\"r1\","
            + "\"source\":\"manual\",\"type\":\"income\",\"walletId\":\"w_bank\"}", LegacyContentHashV1.CanonicalJson(sample));
        Assert.Equal("9bace74b181694b36819775142b82857e9396d3c73afef1003f1fe8b3ab33995", LegacyContentHashV1.Hash(sample));
        Assert.NotEqual(LegacyContentHashV1.Hash(sample), WafraService.ContentHash(sample)); // schema 2 differs
    }

    [Fact]
    public void W57_CreatedChangedInsideTheWindow_UnderSameVersion_IsRefused()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("5", "coffee", note: "created shift")).GetProperty("created").GetProperty("id").GetString()!;
        MakeF7a8885StyleJournal();
        // a same-id, same-(UpdatedAt, DeviceId) replacement that changes only 'created', still inside the [-1 s, +5 s] window
        Tamper(s =>
        {
            var t = s.Tx.Single(x => x.Id == id);
            t.Created = IsoDate.Stamp(DateTimeOffset.Parse(t.Created!, System.Globalization.CultureInfo.InvariantCulture).AddSeconds(2));
        });
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("no longer matches the digest", Output.Text(r));
        Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }

    [Fact]
    public void W57_UnversionedNonMatchingDigest_IsRefused_EvenIfTheRebuildMatches()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("5", "coffee", note: "junk digest")).GetProperty("created").GetProperty("id").GetString()!;
        MakeF7a8885StyleJournal(_ => new string('a', 64));
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("no longer matches the digest", Output.Text(r));
        Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }

    [Fact]
    public void W57_ExplicitSchema1_IsVerifiedLikeUnversioned_UnknownSchema_IsRefused()
    {
        var w = new WriteTools(Ledger());
        var a = Data(w.AddExpense("5", "coffee", note: "schema 1")).GetProperty("created").GetProperty("id").GetString()!;
        MakeF7a8885StyleJournal(schema: 1);
        Data(w.UndoLastWrite());
        Assert.True(WafraService.FindAny(Ledger(false).Load().Tx, a)!.Deleted);

        var b = Data(w.AddExpense("5", "coffee", note: "schema 99")).GetProperty("created").GetProperty("id").GetString()!;
        MakeF7a8885StyleJournal(WafraService.ContentHash, schema: 99);
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("schema 99", Output.Text(r));
        Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, b)!.Deleted);
    }

    // ------------------------------------------------------------------ review 12 (W58: two builds wrote untagged digests)

    [Fact]
    public void W58_Untagged477a8cfDigest_UntouchedRecord_UndoWorks()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("5", "coffee", note: "477a8cf ok")).GetProperty("created").GetProperty("id").GetString()!;
        MakeF7a8885StyleJournal(WafraService.ContentHash); // 477a8cf: schema-2 canonicalizer, no hashSchema tag
        var rec = Ledger(false).LoadAll().Journal.Entries.Last().Records.Single();
        var tx = WafraService.FindAny(Ledger(false).Load().Tx, id)!;
        Assert.Null(rec.HashSchema);
        Assert.Equal(WafraService.ContentHash(tx), rec.Hash);           // genuine schema-2 digest
        Assert.NotEqual(LegacyContentHashV1.Hash(tx), rec.Hash);        // so the schema-1-only rule would have refused it
        Data(w.UndoLastWrite());
        Assert.True(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }

    [Theory]
    [InlineData("note")]
    [InlineData("created")]
    public void W58_Untagged477a8cfDigest_EditedAfterJournaling_IsRefused(string field)
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("5", "coffee", note: "477a8cf edited")).GetProperty("created").GetProperty("id").GetString()!;
        MakeF7a8885StyleJournal(WafraService.ContentHash);
        Tamper(s =>
        {
            var t = s.Tx.Single(x => x.Id == id);
            if (field == "note") t.Note = "changed later";
            else t.Created = IsoDate.Stamp(DateTimeOffset.Parse(t.Created!, System.Globalization.CultureInfo.InvariantCulture).AddSeconds(2)); // inside the window
        });
        var before = File.ReadAllText(_path);
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("no longer matches the digest", Output.Text(r));
        var tx = WafraService.FindAny(Ledger(false).Load().Tx, id)!;
        Assert.False(tx.Deleted);
        Assert.Equal(before, File.ReadAllText(_path)); // nothing written
    }

    [Fact]
    public void W58_ExplicitSchema1_DoesNotAcceptASchema2Digest()
    {
        var w = new WriteTools(Ledger());
        var id = Data(w.AddExpense("5", "coffee", note: "tagged 1, schema-2 digest")).GetProperty("created").GetProperty("id").GetString()!;
        MakeF7a8885StyleJournal(WafraService.ContentHash, schema: 1);
        var r = w.UndoLastWrite();
        Assert.True(r.IsError);
        Assert.Contains("no longer matches the digest", Output.Text(r));
        Assert.False(WafraService.FindAny(Ledger(false).Load().Tx, id)!.Deleted);
    }
}
