using SQLite;
using Wafra.App.Services;
using Wafra.Core;
using Wafra.UI.Services;
using Wafra.Web.Services;

namespace Wafra.Host.Tests;

/// <summary>
/// Review 15 (W70, W71, W72, W73) on the real host stores: ledger generation CAS (SQLite + web), the purge steps the
/// resume relies on, the web purge reporting reminder-cleanup failures, and the SMS allowlist .tmp file.
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteGenerationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wafra-r15-tests", Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_dir, SqliteWafraStore.DatabaseFileName);

    public SqliteGenerationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SQLiteAsyncConnection.ResetPool();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static WafraState WithMember(string name)
    {
        var s = WafraService.DefaultState("en");
        s.Settings.Members.Add(new Member { Id = Guid.NewGuid().ToString("N"), Name = name });
        return s;
    }

    /// <summary>The W70 repro: old ledger rev 1, purge, fresh ledger rev 1, then a stale writer (UI or SMS sibling) saves the
    /// old snapshot with expected revision 1. Before W70 the store accepted it (rev 2) and the old data came back.</summary>
    [Fact]
    public async Task A_stale_snapshot_of_a_purged_ledger_is_refused_even_with_the_same_revision()
    {
        var store = new SqliteWafraStore(DbPath);
        Assert.Equal(1, await store.SaveAsync(WithMember("OLD"), 0, "old-gen"));
        var stale = (await store.LoadAsync())!;                   // e.g. the headless SMS AppState
        Assert.Equal((1L, "old-gen"), (stale.Revision, stale.Generation));

        await store.PurgeAllAsync();
        Assert.Equal(1, await store.SaveAsync(WithMember("FRESH"), 0, "new-gen"));

        await Assert.ThrowsAsync<StoreConflictException>(() => store.SaveAsync(stale.State, stale.Revision, stale.Generation));
        var now = (await store.LoadAsync())!;
        Assert.Equal((1L, "new-gen"), (now.Revision, now.Generation));
        Assert.DoesNotContain(now.State.Settings.Members, m => m.Name == "OLD");
    }

    [Fact]
    public async Task A_row_written_before_W70_loads_as_the_legacy_generation_and_keeps_saving()
    {
        var json = WafraJson.SerializeState(WithMember("LEGACY"));
        using (var conn = new SQLiteConnection(DbPath))
        {
            conn.Execute("CREATE TABLE wafra_state (id INTEGER PRIMARY KEY, version INTEGER, json TEXT NOT NULL, updated_at_utc TEXT, rev INTEGER)");
            conn.Execute("INSERT INTO wafra_state (id, version, json, updated_at_utc, rev) VALUES (1, ?, ?, '2026-01-01', 4)", WafraService.StateVersion, json);
        }
        SQLiteAsyncConnection.ResetPool();

        var store = new SqliteWafraStore(DbPath);
        var snap = (await store.LoadAsync())!;
        Assert.Equal((4L, StoreGeneration.Legacy), (snap.Revision, snap.Generation));
        await Assert.ThrowsAsync<StoreConflictException>(() => store.SaveAsync(snap.State, snap.Revision, "some-other-gen"));
        Assert.Equal(5, await store.SaveAsync(snap.State, snap.Revision, snap.Generation));
        var again = (await new SqliteWafraStore(DbPath).LoadAsync())!;
        Assert.Equal((5L, StoreGeneration.Legacy), (again.Revision, again.Generation));
        Assert.Contains(again.State.Settings.Members, m => m.Name == "LEGACY");
    }

    [Fact]
    public async Task Resume_deletes_only_a_ledger_of_another_generation()
    {
        var store = new SqliteWafraStore(DbPath);
        await store.SaveAsync(WithMember("FRESH"), 0, "fresh");
        Assert.False(await store.DeleteLedgerUnlessGenerationAsync("fresh"));
        Assert.NotNull(await store.LoadAsync());

        Assert.True(await store.DeleteLedgerUnlessGenerationAsync("another"));
        Assert.Null(await store.LoadAsync());
        Assert.False(await store.DeleteLedgerUnlessGenerationAsync("another")); // nothing left
    }

    [Fact]
    public async Task Leftover_cleanup_removes_recovery_copies_but_never_the_live_ledger()
    {
        var store = new SqliteWafraStore(DbPath);
        await store.SaveAsync(WithMember("FRESH"), 0, "fresh");
        File.WriteAllText(DbPath + ".corrupt-20260101000000", "old copy");
        await store.DeleteLeftoversAsync();
        Assert.False(File.Exists(DbPath + ".corrupt-20260101000000"));
        Assert.Contains((await store.LoadAsync())!.State.Settings.Members, m => m.Name == "FRESH"); // live ledger untouched
    }

    [Fact]
    public async Task A_new_ledger_is_never_opened_next_to_an_orphan_journal_of_the_deleted_one()
    {
        // the purge deleted the ledger file but could not delete its journals (they are still here at the next start)
        File.WriteAllText(DbPath + "-wal", "old WAL pages");
        File.WriteAllText(DbPath + "-journal", "old rollback journal");
        var store = new SqliteWafraStore(DbPath);
        Assert.Null(await store.LoadAsync());
        Assert.False(File.Exists(DbPath + "-journal"));
        Assert.False(File.Exists(DbPath + "-wal") && ReadShared(DbPath + "-wal").StartsWith("old WAL", StringComparison.Ordinal));
        Assert.Equal(1, await store.SaveAsync(WithMember("FRESH"), 0, "fresh"));
    }

    /// <summary>Reads a file SQLite may hold open (its new WAL).</summary>
    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        return r.ReadToEnd();
    }

    [Fact]
    public void Purge_marker_file_round_trips_and_clears()
    {
        Assert.Null(PurgeMarkerFile.Read(_dir));
        var m = new DataPurgeMarker("abc123", LedgerDeleted: false);
        PurgeMarkerFile.Write(_dir, m.Serialize());
        Assert.Equal(m, DataPurgeMarker.Parse(PurgeMarkerFile.Read(_dir)));
        PurgeMarkerFile.Write(_dir, (m with { LedgerDeleted = true }).Serialize());
        Assert.True(DataPurgeMarker.Parse(PurgeMarkerFile.Read(_dir))!.LedgerDeleted);
        PurgeMarkerFile.Clear(_dir);
        Assert.Null(PurgeMarkerFile.Read(_dir));
        Assert.Null(DataPurgeMarker.Parse("garbage"));
    }

    /// <summary>W73: the writer goes through sms-allowlist.json.tmp; a leftover .tmp (killed mid-write) is deleted too.</summary>
    [Fact]
    public void Sms_allowlist_purge_deletes_the_cache_and_a_leftover_tmp()
    {
        SmsAllowlistFile.Write(_dir, "[\"BANK\"]");
        Assert.Equal("[\"BANK\"]", SmsAllowlistFile.Read(_dir));
        File.WriteAllText(Path.Combine(_dir, SmsAllowlistFile.FileName + SmsAllowlistFile.TempSuffix), "[\"BANK\",\"OTHER\"]");

        SmsAllowlistFile.Delete(_dir);

        Assert.False(File.Exists(Path.Combine(_dir, SmsAllowlistFile.FileName)));
        Assert.False(File.Exists(Path.Combine(_dir, SmsAllowlistFile.FileName + SmsAllowlistFile.TempSuffix)));
        Assert.Null(SmsAllowlistFile.Read(_dir));
    }

    [Fact]
    public async Task Sms_allowlist_writes_and_purge_share_one_lock()
    {
        // Many writes racing a purge: afterwards either nothing or a complete cache exists, and never a .tmp.
        var writes = Task.Run(() => { for (var i = 0; i < 200; i++) SmsAllowlistFile.Write(_dir, "[\"BANK\"]"); });
        for (var i = 0; i < 50; i++) SmsAllowlistFile.Delete(_dir);
        await writes;
        SmsAllowlistFile.Delete(_dir);
        Assert.Empty(Directory.EnumerateFiles(_dir, SmsAllowlistFile.FileName + "*"));
    }
}

/// <summary>W70/W71/W72 on the web store and purge, against the fake of wafra-web.js.</summary>
public sealed class WebGenerationAndPurgeTests
{
    private static WafraState WithMember(string name)
    {
        var s = WafraService.DefaultState("en");
        s.Settings.Members.Add(new Member { Id = Guid.NewGuid().ToString("N"), Name = name });
        return s;
    }

    /// <summary>W70 repro, web: a stale tab holding the old ledger (rev 1) saves after another tab deleted all data and
    /// saved a fresh ledger (rev 1 again): refused.</summary>
    [Fact]
    public async Task A_stale_tab_cannot_save_the_deleted_ledger_over_the_fresh_one()
    {
        var js = new FakeStorageJs();
        var tabA = new LocalStorageWafraStore(new WafraWebJs(js));
        var tabB = new LocalStorageWafraStore(new WafraWebJs(js));
        Assert.Equal(1, await tabA.SaveAsync(WithMember("OLD"), 0, "old-gen"));
        var stale = (await tabB.LoadAsync())!;
        Assert.Equal((1L, "old-gen"), (stale.Revision, stale.Generation));

        await tabA.PurgeAllAsync();
        Assert.Equal(1, await tabA.SaveAsync(WithMember("FRESH"), 0, "new-gen"));

        await Assert.ThrowsAsync<StoreConflictException>(() => tabB.SaveAsync(stale.State, stale.Revision, stale.Generation));
        var now = (await tabA.LoadAsync())!;
        Assert.Equal("new-gen", now.Generation);
        Assert.DoesNotContain(now.State.Settings.Members, m => m.Name == "OLD");
    }

    [Fact]
    public async Task An_envelope_written_before_W70_loads_as_legacy_and_keeps_saving()
    {
        var js = new FakeStorageJs();
        var state = WafraJson.SerializeState(WithMember("LEGACY"));
        js.Storage[LocalStorageWafraStore.StorageKey] = "{\"wafraStore\":1,\"rev\":3,\"savedAt\":\"2026-01-01T00:00:00Z\",\"state\":" + state + "}";
        var store = new LocalStorageWafraStore(new WafraWebJs(js));
        var snap = (await store.LoadAsync())!;
        Assert.Equal((4L, StoreGeneration.Legacy), (snap.Revision, snap.Generation));
        await Assert.ThrowsAsync<StoreConflictException>(() => store.SaveAsync(snap.State, snap.Revision, "other"));
        Assert.Equal(5, await store.SaveAsync(snap.State, snap.Revision, snap.Generation));
        Assert.Contains((await store.LoadAsync())!.State.Settings.Members, m => m.Name == "LEGACY");
    }

    private static (WebDeviceDataPurge Purge, LocalStorageWafraStore Store, FakeStorageJs Js) Web()
    {
        var js = new FakeStorageJs();
        var wjs = new WafraWebJs(js);
        var store = new LocalStorageWafraStore(wjs);
        return (new WebDeviceDataPurge(store, wjs), store, js);
    }

    [Fact]
    public async Task Web_purge_completes_and_removes_every_key_and_the_marker()
    {
        var (purge, store, js) = Web();
        await store.SaveAsync(WithMember("OLD"), 0, "old");
        js.Storage["wafra.net.v1.unsaved"] = "{}";
        js.Storage["wafra.notif.v1"] = "{}";
        js.Storage["other-app"] = "keep";

        Assert.Equal(DataPurgeOutcome.Completed, await purge.PurgeAsync("fresh"));
        Assert.Equal(["other-app"], js.Storage.Keys.ToList());
        Assert.Equal(1, js.NotifClears);
    }

    /// <summary>W72: a reminder-cleanup failure (e.g. a service-worker notification that could not be closed) is reported to
    /// the purge, which keeps its marker and finishes on the next start, never deleting the fresh ledger.</summary>
    [Fact]
    public async Task Web_reminder_cleanup_failures_surface_and_are_retried_on_the_next_start()
    {
        var (purge, store, js) = Web();
        await store.SaveAsync(WithMember("OLD"), 0, "old");
        js.NotifClearErrors = ["sw-close:InvalidStateError"];

        Assert.Equal(DataPurgeOutcome.CleanupPending, await purge.PurgeAsync("fresh"));
        Assert.True(js.Storage.ContainsKey(LocalStorageWafraStore.PurgeMarkerKey));
        Assert.Null(await store.LoadAsync());                      // the ledger itself is gone
        Assert.Equal(1, await store.SaveAsync(WithMember("FRESH"), 0, "fresh"));

        js.NotifClearErrors = [];
        Assert.False(await purge.ResumePendingAsync());           // next start: nothing pending afterwards
        Assert.False(js.Storage.ContainsKey(LocalStorageWafraStore.PurgeMarkerKey));
        var kept = (await store.LoadAsync())!;
        Assert.Equal("fresh", kept.Generation);
        Assert.Contains(kept.State.Settings.Members, m => m.Name == "FRESH");
    }

    [Fact]
    public async Task Web_purge_that_cannot_write_its_marker_changes_nothing()
    {
        var (purge, store, js) = Web();
        await store.SaveAsync(WithMember("OLD"), 0, "old");
        js.FailSet = true;
        await Assert.ThrowsAsync<DataPurgeNotStartedException>(() => purge.PurgeAsync("fresh"));
        Assert.Contains((await store.LoadAsync())!.State.Settings.Members, m => m.Name == "OLD");
    }

    [Fact]
    public async Task Web_purge_that_cannot_remove_the_ledger_changes_nothing()
    {
        var (purge, store, js) = Web();
        await store.SaveAsync(WithMember("OLD"), 0, "old");
        js.FailRemove.Add(LocalStorageWafraStore.StorageKey);
        await Assert.ThrowsAsync<DataPurgeNotStartedException>(() => purge.PurgeAsync("fresh"));
        Assert.False(js.Storage.ContainsKey(LocalStorageWafraStore.PurgeMarkerKey));
        Assert.Contains((await store.LoadAsync())!.State.Settings.Members, m => m.Name == "OLD");
        Assert.Equal(0, js.NotifClears);
    }
}
