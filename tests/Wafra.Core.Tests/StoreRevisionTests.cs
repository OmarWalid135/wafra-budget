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
        Assert.Equal(1L, await store.SaveAsync(Fresh(), 0));
        await Assert.ThrowsAsync<StoreConflictException>(() => store.SaveAsync(Fresh(), 0)); // 0 = must not exist
        Assert.Equal(2L, await store.SaveAsync(Fresh(), 1));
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
        await store.SaveAsync(headless.State, headless.Revision);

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
}
