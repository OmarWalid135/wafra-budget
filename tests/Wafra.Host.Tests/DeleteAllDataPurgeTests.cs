using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.JSInterop;
using SQLite;
using Wafra.App.Services;
using Wafra.Core;
using Wafra.Web.Services;

namespace Wafra.Host.Tests;

/// <summary>
/// W64: "Delete all data" must erase every Wafra-controlled copy, not just overwrite the ledger. Both stores: the purge
/// removes the ledger and every recovery copy / unsaved stash, and the next save is a first-run save (revision 0).
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqlitePurgeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wafra-purge-tests", Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_dir, SqliteWafraStore.DatabaseFileName);

    public SqlitePurgeTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SQLiteAsyncConnection.ResetPool();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    [Fact]
    public async Task Purge_deletes_the_ledger_journals_and_every_recovery_copy_and_keeps_other_files()
    {
        var store = new SqliteWafraStore(DbPath);
        var s = WafraService.DefaultState("en");
        s.Settings.Members.Add(new Member { Id = "m1", Name = "SECRET-NAME" });
        Assert.Equal(1, await store.SaveAsync(s, 0, "gen1"));
        // an earlier Recovery "start fresh" left copies next to the ledger
        await store.ResetAsync();
        Assert.Equal(1, await store.SaveAsync(WafraService.DefaultState("en"), 0, "gen1"));
        File.WriteAllText(DbPath + ".corrupt-20260101000000", "old ledger copy SECRET-NAME");
        File.WriteAllText(Path.Combine(_dir, "unrelated.txt"), "not Wafra's ledger");
        Assert.Contains(Directory.EnumerateFiles(_dir), f => Path.GetFileName(f).StartsWith(SqliteWafraStore.DatabaseFileName + ".corrupt-"));

        await store.PurgeAllAsync();

        var left = Directory.EnumerateFiles(_dir).Select(Path.GetFileName).ToList();
        Assert.Equal(["unrelated.txt"], left);
        Assert.Null(await store.LoadAsync());                                 // nothing stored: first run
        Assert.Equal(1, await store.SaveAsync(WafraService.DefaultState("en"), 0, "gen1")); // fresh ledger = first-run save
        var after = (await store.LoadAsync())!;
        Assert.DoesNotContain(after.State.Settings.Members, m => m.Name == "SECRET-NAME");
        await store.DisposeAsync();
        SQLiteAsyncConnection.ResetPool();
        foreach (var f in Directory.EnumerateFiles(_dir))
            Assert.DoesNotContain("SECRET-NAME", File.ReadAllText(f, System.Text.Encoding.Latin1));
    }

    [Fact]
    public async Task Purge_unblocks_a_store_that_refused_writes()
    {
        File.WriteAllText(DbPath, "this is not a sqlite database");
        var store = new SqliteWafraStore(DbPath);
        await Assert.ThrowsAnyAsync<Exception>(() => store.LoadAsync());
        await store.PurgeAllAsync();
        Assert.Null(await store.LoadAsync());
        Assert.Equal(1, await store.SaveAsync(WafraService.DefaultState("en"), 0, "gen1"));
    }
}

/// <summary>The web store against an in-memory fake of wafra-web.js's localStorage functions.</summary>
public sealed class LocalStoragePurgeTests
{
    [Fact]
    public async Task Purge_removes_every_wafra_key_unsaved_and_recovery_copies_but_not_other_keys()
    {
        var js = new FakeStorageJs();
        var store = new LocalStorageWafraStore(new WafraWebJs(js));
        Assert.Null(await store.LoadAsync());
        Assert.Equal(1, await store.SaveAsync(WafraService.DefaultState("en"), 0, "gen1"));
        js.Storage["wafra.net.v1.unsaved"] = "{\"stash\":\"SECRET\"}";
        js.Storage["wafra.net.v1.corrupt.20260101000000"] = "old SECRET";
        js.Storage["wafra.notif.v1"] = "{\"items\":[{\"body\":\"SECRET 25 JOD\"}]}";
        js.Storage["wafra-store:wafra.net.v1.lock"] = "token:1";
        js.Storage["other-app.setting"] = "keep me";

        await store.PurgeAllAsync();

        Assert.Equal(["other-app.setting"], js.Storage.Keys.ToList());
        Assert.Null(await store.LoadAsync());                                  // first run
        Assert.Equal(1, await store.SaveAsync(WafraService.DefaultState("en"), 0, "gen1")); // fresh ledger, revision 0 expected
    }

    [Theory]
    [InlineData("wafra.net.v1", true)]
    [InlineData("wafra.net.v1.unsaved", true)]
    [InlineData("wafra.net.v1.corrupt.20260101000000", true)]
    [InlineData("wafra.notif.v1", true)]
    [InlineData("wafra-store:wafra.net.v1.lock", true)]
    [InlineData("wafrax", false)]
    [InlineData("theme", false)]
    public void Wafra_keys_are_recognised(string key, bool expected) => Assert.Equal(expected, LocalStorageWafraStore.IsWafraKey(key));

    [Fact]
    public async Task Purge_fails_loudly_when_storage_cannot_be_listed()
    {
        var js = new FakeStorageJs { Unlistable = true };
        var store = new LocalStorageWafraStore(new WafraWebJs(js));
        await Assert.ThrowsAsync<IOException>(() => store.PurgeAllAsync());
    }
}

/// <summary>Same contract as wwwroot/js/wafra-web.js (storageRead/Set/Remove/Cas/Keys, watch/persist, notifClear).</summary>
internal sealed class FakeStorageJs : IJSRuntime, IJSObjectReference
{
    public readonly Dictionary<string, string> Storage = new(StringComparer.Ordinal);
    public bool Unlistable;
    /// <summary>Errors notifClear reports (W72: never swallowed); empty = ok.</summary>
    public string[] NotifClearErrors = [];
    public int NotifClears;
    /// <summary>Keys whose removal fails (QuotaExceeded-like error name returned).</summary>
    public readonly HashSet<string> FailRemove = new(StringComparer.Ordinal);
    public bool FailSet;

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, default, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        object? result = identifier switch
        {
            "import" => this,
            "storageRead" => Read((string)args![0]!),
            "storageSet" => Set((string)args![0]!, (string)args[1]!),
            "storageRemove" => Remove((string)args![0]!),
            "storageKeys" => Unlistable ? null : Storage.Keys.ToArray(),
            "storageCas" => Cas((string)args![0]!, args[1] is null ? null : Convert.ToInt64(args[1]), (string)args[2]!, (string)args[3]!),
            "persistStorage" => true,
            "notifClear" => NotifClear(),
            _ => default(TValue),
        };
        return ValueTask.FromResult((TValue)result!);
    }

    private static string? GenOf(string v) => JsonNode.Parse(v)?["gen"]?.GetValue<string>();

    private LocalStorageWafraStore.ReadResult Read(string key) =>
        Storage.TryGetValue(key, out var v)
            ? new() { Status = "ok", Value = v, Rev = v.StartsWith("{\"wafraStore\"", StringComparison.Ordinal) ? JsonNode.Parse(v)?["rev"]?.GetValue<long>() ?? 0 : 0,
                      Gen = v.StartsWith("{\"wafraStore\"", StringComparison.Ordinal) ? GenOf(v) : null }
            : new() { Status = "missing" };

    private string Set(string key, string value) { if (FailSet) return "QuotaExceededError"; Storage[key] = value; return ""; }
    private string Remove(string key) { if (FailRemove.Contains(key)) return "SecurityError"; Storage.Remove(key); return ""; }

    private LocalStorageWafraStore.CasResult Cas(string key, long? expected, string gen, string stateJson)
    {
        long? cur = Storage.TryGetValue(key, out var v) ? JsonNode.Parse(v)?["rev"]?.GetValue<long>() ?? 0 : null;
        var same = expected is null ? cur is null : cur == expected && (GenOf(v!) ?? StoreGeneration.Legacy) == gen;
        if (!same) return new() { Status = "conflict" };
        var rev = (cur ?? -1) + 1;
        Storage[key] = JsonSerializer.Serialize(new { wafraStore = 1, rev, gen, state = JsonNode.Parse(stateJson) });
        return new() { Status = "ok", Rev = rev };
    }

    private WebDeviceDataPurge.NotifClearResult NotifClear()
    {
        NotifClears++;
        Storage.Remove("wafra.notif.v1");
        return new() { Ok = NotifClearErrors.Length == 0, Errors = NotifClearErrors };
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
