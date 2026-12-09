using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>W31: the expected revision travels with the loaded snapshot (IWafraStore compare-and-swap).</summary>
public sealed class StoreRevisionTests : TestBase
{
    [Fact]
    public async Task EmptyStoreStartsAtZeroAndRevisionsIncrease()
    {
        var store = new InMemoryWafraStore();
        Assert.Null(await store.LoadAsync());
        Assert.Equal(1L, await store.SaveAsync(Fresh(), 0, "gen1"));
        await Assert.ThrowsAsync<StoreConflictException>(() => store.SaveAsync(Fresh(), 0, "gen1")); // 0 = must not exist
        Assert.Equal(2L, await store.SaveAsync(Fresh(), 1, "gen1"));
        var snap = (await store.LoadAsync())!;
        Assert.Equal((2L, 2), (snap.Revision, store.Saves));
        Assert.Equal(1L, new InMemoryWafraStore(Fresh()).Revision);
    }

    [Fact]
    public async Task StaleSnapshotCannotOverwriteAnotherWriter()
    {
        var store = new InMemoryWafraStore(Fresh());
        var ui = new WafraSession(store, Core);
        await ui.LoadAsync();
        var revAtLoad = ui.Revision;

        // a second writer (the headless SMS capture) saves in between
        var headless = (await store.LoadAsync())!;
        Exp(headless.State, "cat_food", 5, "2026-12-08", "w_cash");
        await store.SaveAsync(headless.State, headless.Revision, headless.Generation);

        // re-reading the store elsewhere must not bless the UI's old snapshot: its save still carries revAtLoad
        _ = await store.LoadAsync();
        await Assert.ThrowsAsync<StoreConflictException>(() => ui.MutateAsync((c, s) => Exp(s, "cat_food", 7, "2026-12-08", "w_cash")));
        Assert.Equal(revAtLoad, ui.Revision);
        Assert.Single((await store.LoadAsync())!.State.Tx); // the capture survived

        // reload installs state + revision together, then the edit goes through
        await ui.LoadAsync();
        await ui.MutateAsync((c, s) => Exp(s, "cat_food", 7, "2026-12-08", "w_cash"));
        var final = (await store.LoadAsync())!;
        Assert.Equal((2, ui.Revision), (final.State.Tx.Count, final.Revision));
    }

    /// <summary>W70 repro: old ledger saved at revision 1, purged, fresh ledger saved at revision 1, then a stale writer
    /// saves the OLD snapshot with expected revision 1: refused because the generation differs.</summary>
    [Fact]
    public async Task StaleSnapshotOfADeletedLedgerIsRefusedEvenWithTheSameRevision()
    {
        var store = new InMemoryWafraStore();
        var old = new WafraSession(store, Core);
        await old.LoadAsync("en");                                    // first run: saved at revision 1, new generation
        Assert.Equal(1L, old.Revision);

        store.Clear();                                                 // Delete all data
        var fresh = new WafraSession(store, Core);
        await fresh.LoadAsync("en");                                   // fresh ledger: revision 1 again
        Assert.Equal(1L, fresh.Revision);
        Assert.NotEqual(old.Generation, fresh.Generation);

        await Assert.ThrowsAsync<StoreConflictException>(() => old.MutateAsync((c, s) => Exp(s, "cat_food", 9, "2026-12-08", "w_cash")));
        Assert.Empty((await store.LoadAsync())!.State.Tx);
        Assert.Equal((1L, fresh.Generation), (store.Revision, store.Generation));
    }

    [Fact]
    public void GenerationsAreValidatedForTheWebEnvelope()
    {
        Assert.True(StoreGeneration.IsValid(StoreGeneration.New()));
        Assert.True(StoreGeneration.IsValid(StoreGeneration.Legacy));
        Assert.False(StoreGeneration.IsValid(""));
        Assert.False(StoreGeneration.IsValid("a\"b"));
        Assert.False(StoreGeneration.IsValid(new string('a', 65)));
        Assert.Equal(StoreGeneration.Legacy, StoreGeneration.Normalize(null));
    }
}
