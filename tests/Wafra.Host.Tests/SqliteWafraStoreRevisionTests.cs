using SQLite;
using Wafra.App.Services;
using Wafra.Core;

namespace Wafra.Host.Tests;

/// <summary>W18/W31: persisted revision + compare-and-swap bound to the loaded snapshot (StoreSnapshot.Revision).</summary>
[Collection(SqliteCollection.Name)]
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

    private static void AddMember(WafraState s, string name) =>
        s.Settings.Members.Add(new Member { Id = Guid.NewGuid().ToString("N"), Name = name });

    private static int Count(WafraState s, string name) => s.Settings.Members.Count(m => m.Name == name);

    private async Task<SqliteWafraStore> SeededAsync()
    {
        var store = new SqliteWafraStore(DbPath);
        Assert.Null(await store.LoadAsync());
        Assert.Equal(1, await store.SaveAsync(NewState(), 0, "gen1"));
        return store;
    }

    [Fact]
    public async Task Load_returns_the_revision_and_save_returns_the_next_one()
    {
        var store = await SeededAsync();
        var snap = (await store.LoadAsync())!;
        Assert.Equal(1, snap.Revision);
        AddMember(snap.State, "A");
        Assert.Equal(2, await store.SaveAsync(snap.State, snap.Revision, snap.Generation));

        var again = (await new SqliteWafraStore(DbPath).LoadAsync())!;
        Assert.Equal(2, again.Revision);
        Assert.Equal(1, Count(again.State, "A"));
    }

    /// <summary>
    /// W31 (review 3). AppState holds snapshot r1. A headless SMS capture commits r2. AppState starts a reload: the reload
    /// reads the row (r2) but is paused before it publishes that state. AppState then saves its OLD snapshot. Before W31,
    /// the reload had already advanced the store's mutable known revision, so the stale save passed the check and erased
    /// the capture. Now the revision travels with the snapshot, so the stale save is refused.
    /// </summary>
    [Fact]
    public async Task Stale_snapshot_is_refused_even_after_an_unpublished_reload_on_the_same_store()
    {
        var store = await SeededAsync();
        var ui = (await store.LoadAsync())!;                    // AppState's published snapshot (r1)

        var headless = (await store.LoadAsync())!;              // SMS receiver, same store instance (singleton)
        AddMember(headless.State, "capture");
        await store.SaveAsync(headless.State, headless.Revision, headless.Generation); // r2

        var reloadInFlight = await store.LoadAsync();           // reload read the row (r2) ... paused, NOT published
        Assert.Equal(2, reloadInFlight!.Revision);

        AddMember(ui.State, "ui-edit");                         // mutation on the old snapshot
        await Assert.ThrowsAsync<StoreConflictException>(() => store.SaveAsync(ui.State, ui.Revision, ui.Generation));

        var final = (await store.LoadAsync())!;
        Assert.Equal(1, Count(final.State, "capture"));         // the capture survived
        Assert.Equal(2, final.Revision);
    }

    [Fact]
    public async Task Ui_save_after_a_headless_save_conflicts_and_reload_replay_keeps_both()
    {
        var store = await SeededAsync();
        var ui = (await store.LoadAsync())!;
        var hs = (await store.LoadAsync())!;
        AddMember(hs.State, "capture");
        await store.SaveAsync(hs.State, hs.Revision, hs.Generation);

        AddMember(ui.State, "ui-edit");
        await Assert.ThrowsAsync<StoreConflictException>(() => store.SaveAsync(ui.State, ui.Revision, ui.Generation));

        var reloaded = (await store.LoadAsync())!;
        AddMember(reloaded.State, "ui-edit");
        await store.SaveAsync(reloaded.State, reloaded.Revision, reloaded.Generation);
        var final = (await store.LoadAsync())!;
        Assert.Equal(1, Count(final.State, "capture"));
        Assert.Equal(1, Count(final.State, "ui-edit"));
    }

    [Fact]
    public async Task Headless_save_after_a_ui_save_conflicts_and_replay_succeeds()
    {
        var store = await SeededAsync();
        var hs = (await store.LoadAsync())!;
        var us = (await store.LoadAsync())!;
        AddMember(us.State, "ui-edit");
        await store.SaveAsync(us.State, us.Revision, us.Generation);

        AddMember(hs.State, "capture");
        await Assert.ThrowsAsync<StoreConflictException>(() => store.SaveAsync(hs.State, hs.Revision, hs.Generation));

        var again = (await store.LoadAsync())!;                  // SmsIngestHost replay on fresh state
        AddMember(again.State, "capture");
        await store.SaveAsync(again.State, again.Revision, again.Generation);

        var final = (await store.LoadAsync())!;
        Assert.Equal(1, Count(final.State, "capture"));
        Assert.Equal(1, Count(final.State, "ui-edit"));
    }

    [Fact]
    public async Task First_run_two_writers_second_one_conflicts()
    {
        var a = new SqliteWafraStore(DbPath);
        var b = new SqliteWafraStore(DbPath);
        Assert.Null(await a.LoadAsync());
        Assert.Null(await b.LoadAsync());
        await a.SaveAsync(NewState(), 0, "gen1");
        await Assert.ThrowsAsync<StoreConflictException>(() => b.SaveAsync(NewState(), 0, "gen1"));
    }

    [Fact]
    public async Task Concurrent_writers_on_one_store_with_retry_lose_no_update()
    {
        var store = await SeededAsync();
        const int perWriter = 15;
        async Task Writer(string name)
        {
            for (var i = 0; i < perWriter; i++)
            {
                while (true)
                {
                    var snap = (await store.LoadAsync())!;
                    AddMember(snap.State, name);
                    await Task.Yield();
                    try { await store.SaveAsync(snap.State, snap.Revision, snap.Generation); break; }
                    catch (StoreConflictException) { /* reload and replay */ }
                }
            }
        }

        await Task.WhenAll(Task.Run(() => Writer("w1")), Task.Run(() => Writer("w2")), Task.Run(() => Writer("w3")));

        var final = (await store.LoadAsync())!;
        Assert.Equal(perWriter, Count(final.State, "w1"));
        Assert.Equal(perWriter, Count(final.State, "w2"));
        Assert.Equal(perWriter, Count(final.State, "w3"));
        Assert.Equal(1 + 3 * perWriter, final.Revision);
    }

    [Fact]
    public async Task Legacy_row_without_rev_column_reads_as_revision_1_and_upgrades()
    {
        var json = WafraJson.SerializeState(NewState());
        using (var conn = new SQLiteConnection(DbPath))
        {
            conn.Execute("CREATE TABLE wafra_state (id INTEGER PRIMARY KEY, version INTEGER, json TEXT NOT NULL, updated_at_utc TEXT)");
            conn.Execute("INSERT INTO wafra_state (id, version, json, updated_at_utc) VALUES (1, ?, ?, '2026-01-01')", WafraService.StateVersion, json);
        }
        SQLiteAsyncConnection.ResetPool();

        var store = new SqliteWafraStore(DbPath);
        var snap = (await store.LoadAsync())!;
        Assert.Equal(1, snap.Revision);
        await Assert.ThrowsAsync<StoreConflictException>(() => store.SaveAsync(snap.State, 0, "gen1")); // a "first run" save must not overwrite it
        AddMember(snap.State, "after-upgrade");
        Assert.Equal(2, await store.SaveAsync(snap.State, snap.Revision, snap.Generation));
    }

    [Fact]
    public async Task Reset_leaves_no_row_so_the_next_save_expects_revision_0()
    {
        var store = await SeededAsync();
        await store.ResetAsync();
        Assert.Null(await store.LoadAsync());
        Assert.Equal(1, await store.SaveAsync(NewState(), 0, "gen1"));
    }
}
