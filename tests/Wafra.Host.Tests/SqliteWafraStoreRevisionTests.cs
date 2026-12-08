using SQLite;
using Wafra.App.Services;
using Wafra.Core;

namespace Wafra.Host.Tests;

/// <summary>W18 (review 2): persisted revision + compare-and-swap in SqliteWafraStore.</summary>
public sealed class SqliteWafraStoreRevisionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wafra-store-tests", Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_dir, SqliteWafraStore.DatabaseFileName);

    public SqliteWafraStoreRevisionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SQLiteAsyncConnection.ResetPool();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static WafraState NewState() => WafraService.DefaultState("en");

    private static void AddMember(WafraState s, string name) => s.Settings.Members.Add(new Member { Id = Guid.NewGuid().ToString("N"), Name = name });

    private static int Count(WafraState s, string name) => s.Settings.Members.Count(m => m.Name == name);

    [Fact]
    public async Task Save_increments_the_persisted_revision()
    {
        var store = new SqliteWafraStore(DbPath);
        Assert.Null(await store.LoadAsync());
        await store.SaveAsync(NewState());
        Assert.Equal(1, store.KnownRevision);
        var s = (await store.LoadAsync())!;
        AddMember(s, "A");
        await store.SaveAsync(s);
        Assert.Equal(2, store.KnownRevision);

        var other = store.CreateSibling();
        Assert.Equal(1, Count((await other.LoadAsync())!, "A"));
        Assert.Equal(2, other.KnownRevision);
    }

    [Fact]
    public async Task Ui_save_after_a_headless_save_conflicts_instead_of_overwriting()
    {
        var ui = new SqliteWafraStore(DbPath);
        await ui.LoadAsync();
        await ui.SaveAsync(NewState());

        // UI has state rev 1 in memory; the SMS receiver (own instance) loads, ingests, saves -> rev 2.
        var uiState = (await ui.LoadAsync())!;
        var headless = ui.CreateSibling();
        var hs = (await headless.LoadAsync())!;
        AddMember(hs, "capture");
        await headless.SaveAsync(hs);

        // UI saves its stale state: must be refused, not silently drop the capture.
        AddMember(uiState, "ui-edit");
        await Assert.ThrowsAsync<StoreConflictException>(() => ui.SaveAsync(uiState));

        // Reload (what ExternalChange triggers) + re-apply -> both survive.
        var reloaded = (await ui.LoadAsync())!;
        AddMember(reloaded, "ui-edit");
        await ui.SaveAsync(reloaded);
        var final = (await headless.CreateSibling().LoadAsync())!;
        Assert.Equal(1, Count(final, "capture"));
        Assert.Equal(1, Count(final, "ui-edit"));
    }

    [Fact]
    public async Task Headless_save_after_a_ui_save_conflicts_and_replay_succeeds()
    {
        var ui = new SqliteWafraStore(DbPath);
        await ui.LoadAsync();
        await ui.SaveAsync(NewState());

        var headless = ui.CreateSibling();
        var hs = (await headless.LoadAsync())!;      // headless loaded rev 1
        var us = (await ui.LoadAsync())!;
        AddMember(us, "ui-edit");
        await ui.SaveAsync(us);                        // UI commits rev 2 first

        AddMember(hs, "capture");
        await Assert.ThrowsAsync<StoreConflictException>(() => headless.SaveAsync(hs));

        // SmsIngestHost replay: reload, re-run the (idempotent) ingest, save.
        var again = (await headless.LoadAsync())!;
        AddMember(again, "capture");
        await headless.SaveAsync(again);

        var final = (await ui.CreateSibling().LoadAsync())!;
        Assert.Equal(1, Count(final, "capture"));
        Assert.Equal(1, Count(final, "ui-edit"));
    }

    [Fact]
    public async Task First_run_two_writers_second_one_conflicts()
    {
        var a = new SqliteWafraStore(DbPath);
        var b = a.CreateSibling();
        Assert.Null(await a.LoadAsync());
        Assert.Null(await b.LoadAsync());
        await a.SaveAsync(NewState());
        await Assert.ThrowsAsync<StoreConflictException>(() => b.SaveAsync(NewState()));
    }

    [Fact]
    public async Task Concurrent_writers_with_retry_lose_no_update()
    {
        var seed = new SqliteWafraStore(DbPath);
        await seed.LoadAsync();
        await seed.SaveAsync(NewState());

        const int perWriter = 15;
        var conflicts = 0;
        async Task Writer(string name)
        {
            var store = seed.CreateSibling();
            for (var i = 0; i < perWriter; i++)
            {
                while (true)
                {
                    var s = (await store.LoadAsync())!;
                    AddMember(s, name);
                    await Task.Yield();
                    try { await store.SaveAsync(s); break; }
                    catch (StoreConflictException) { Interlocked.Increment(ref conflicts); }
                }
            }
        }

        await Task.WhenAll(Task.Run(() => Writer("w1")), Task.Run(() => Writer("w2")), Task.Run(() => Writer("w3")));

        var final = (await seed.CreateSibling().LoadAsync())!;
        Assert.Equal(perWriter, Count(final, "w1"));
        Assert.Equal(perWriter, Count(final, "w2"));
        Assert.Equal(perWriter, Count(final, "w3"));
    }

    [Fact]
    public async Task Legacy_row_without_rev_column_loads_and_upgrades()
    {
        // A database written before review 2 (no rev column).
        var json = WafraJson.SerializeState(NewState());
        using (var conn = new SQLiteConnection(DbPath))
        {
            conn.Execute("CREATE TABLE wafra_state (id INTEGER PRIMARY KEY, version INTEGER, json TEXT NOT NULL, updated_at_utc TEXT)");
            conn.Execute("INSERT INTO wafra_state (id, version, json, updated_at_utc) VALUES (1, ?, ?, '2026-01-01')", WafraService.StateVersion, json);
        }
        SQLiteAsyncConnection.ResetPool();

        var store = new SqliteWafraStore(DbPath);
        var s = await store.LoadAsync();
        Assert.NotNull(s);
        Assert.Equal(0, store.KnownRevision);
        AddMember(s!, "after-upgrade");
        await store.SaveAsync(s!);
        Assert.Equal(1, store.KnownRevision);
    }
}
