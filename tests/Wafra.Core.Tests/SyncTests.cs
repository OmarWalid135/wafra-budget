using Wafra.Core;

namespace Wafra.Core.Tests;

public class SyncTests : TestBase
{
    [Fact]
    public void MutationsStampUpdatedAtAndDeviceId()
    {
        var s = Fresh();
        var t = Exp(s, "cat_food", 5, "2026-12-01");
        Assert.Equal(s.Settings.DeviceId, t.DeviceId);
        Assert.True(t.UpdatedAt > DateTimeOffset.MinValue);
        var before = t.UpdatedAt;
        Core.UpdateTx(s, t.Id, new TxPatch { Amount = 6 });
        Assert.True(t.UpdatedAt > before);
        Core.SetBudget(s, "cat_food", 50);
        Assert.Equal(s.Settings.DeviceId, WafraService.GetCategory(s, "cat_food")!.DeviceId);
        Assert.Equal(DateTimeOffset.MinValue, WafraService.GetCategory(s, "cat_coffee")!.UpdatedAt);
    }

    [Fact]
    public void SoftDeleteExcludedFromEverything()
    {
        var s = Pro(Fresh());
        Inc(s, "cat_salary", 100, "2026-12-01");
        var t = Exp(s, "cat_food", 30, "2026-12-02", "w_cash");
        Core.DeleteTx(s, t.Id);
        Assert.True(t.Deleted);
        Assert.Contains(t, s.Tx);
        Assert.Equal(100m, WafraService.WalletBalance(s, "w_cash"));
        Assert.Equal(0m, WafraService.MonthSummary(s, T).Expense);
        Assert.DoesNotContain(Core.QuickPicks(s, 6, T), q => q.CatId == "cat_food");
        Assert.DoesNotContain("Food", WafraService.ToCsv(s));
        Assert.Null(Core.AddTx(s, new TxInput { Id = t.Id, Type = TxType.Expense, CatId = "cat_food", Amount = 1 })); // not resurrected
        var a = Core.AddAsset(s, new AssetInput { Kind = AssetKind.Property, Name = "Flat", Value = 1000 });
        var d = Core.AddDebt(s, new DebtInput { Person = "A", Direction = DebtDirection.Lent, Amount = 40, WalletId = "w_cash" });
        Core.PayDebt(s, d.Id, 10, T, "w_cash");
        Assert.Equal(new NetWorth(70, 1000, 0, 30, 0, 0, 1100), WafraService.NetWorth(s, T));
        Core.DeleteAsset(s, a.Id); Core.DeleteDebt(s, d.Id);
        Assert.True(s.DebtPayments.All(p => p.Deleted));
        Assert.Equal(new NetWorth(100, 0, 0, 0, 0, 0, 100), WafraService.NetWorth(s, T));
        Assert.DoesNotContain(Core.TodayBriefing(s, T), b => b.Kind == BriefingKind.Debt);
    }

    [Fact]
    public void DeletedRecurringOccurrenceIsNotReposted()
    {
        var s = Fresh();
        var r = Core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, CatId = "cat_rent", Amount = 250, Freq = RecurrenceFreq.Monthly, Day = 1 }, D("2026-11-01"));
        Core.PostDueRecurring(s, T);
        Core.DeleteTx(s, "rec_" + r.Id + "_2026-12-01");
        r.NextDate = D("2026-11-01");
        Assert.Empty(Core.PostDueRecurring(s, T));
        Assert.Single(WafraService.Live(s.Tx));
    }

    private (WafraState a, WafraState b, string txId) TwoDevices()
    {
        var a = Fresh();
        var t = Exp(a, "cat_food", 10, "2026-12-01");
        var b = Fresh();
        Core.ImportJson(b, Core.ExportJson(a));
        Assert.NotEqual(a.Settings.DeviceId, b.Settings.DeviceId);
        return (a, b, t.Id);
    }

    [Fact]
    public void LastWriteWinsBothDirections()
    {
        var (a, b, id) = TwoDevices();
        Core.UpdateTx(a, id, new TxPatch { Amount = 11 });   // earlier
        Core.UpdateTx(b, id, new TxPatch { Amount = 12 });   // later (clock advances)
        var fileA = Core.ExportJson(a); var fileB = Core.ExportJson(b);
        Core.MergeHousehold(a, fileB);
        Core.MergeHousehold(b, fileA);
        Assert.Equal(12m, WafraService.Find(a.Tx, id)!.Amount);
        Assert.Equal(12m, WafraService.Find(b.Tx, id)!.Amount);
        Assert.Equal(b.Settings.DeviceId, WafraService.Find(a.Tx, id)!.DeviceId);
    }

    [Fact]
    public void TieBrokenByDeviceIdOrdinal()
    {
        var (a, b, id) = TwoDevices();
        var stamp = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
        var ta = WafraService.Find(a.Tx, id)!; ta.Amount = 1; ta.UpdatedAt = stamp; ta.DeviceId = "dev-a";
        var tb = WafraService.Find(b.Tx, id)!; tb.Amount = 2; tb.UpdatedAt = stamp; tb.DeviceId = "dev-b";
        var fileA = Core.ExportJson(a); var fileB = Core.ExportJson(b);
        Core.MergeHousehold(a, fileB);
        Core.MergeHousehold(b, fileA);
        Assert.Equal(2m, WafraService.Find(a.Tx, id)!.Amount);
        Assert.Equal(2m, WafraService.Find(b.Tx, id)!.Amount);
    }

    [Fact]
    public void TombstonePropagatesAndOlderEditDoesNotResurrect()
    {
        var (a, b, id) = TwoDevices();
        Core.UpdateTx(a, id, new TxPatch { Note = "edit" });
        var oldEdit = Core.ExportJson(a);
        Core.DeleteTx(b, id);
        Core.MergeHousehold(a, Core.ExportJson(b));
        Assert.Null(WafraService.Find(a.Tx, id));
        Assert.Equal(0m, WafraService.MonthSummary(a, T).Expense);
        Core.MergeHousehold(b, oldEdit);
        Assert.Null(WafraService.Find(b.Tx, id));
    }

    [Fact]
    public void MergeIsIdempotent()
    {
        var (a, b, id) = TwoDevices();
        Core.UpdateTx(b, id, new TxPatch { Amount = 99 });
        Exp(b, "cat_coffee", 2, "2026-12-03");
        var file = Core.ExportJson(b);
        var first = Core.MergeHousehold(a, file);
        Assert.Equal((1, 1), (first.Added, first.Updated));
        var snap = Snap(a);
        var second = Core.MergeHousehold(a, file);
        Assert.Equal((0, 0), (second.Added, second.Updated));
        Assert.Equal(snap, Snap(a));
    }

    [Fact]
    public void MergeValidatesBeforeMutating()
    {
        var (a, b, _) = TwoDevices();
        Exp(b, "cat_coffee", 2, "2026-12-03");
        var node = System.Text.Json.Nodes.JsonNode.Parse(Core.ExportJson(b))!; var txs = node["state"]!["tx"]!.AsArray(); txs[txs.Count - 1]!["catId"] = "cat_ghost"; var bad = node.ToJsonString();
        var snap = Snap(a);
        Throws(ErrorCodes.Backup, () => Core.MergeHousehold(a, bad));
        Assert.Equal(snap, Snap(a));
    }

    [Fact]
    public void Purge()
    {
        var s = Fresh();
        var t1 = Exp(s, "cat_food", 1, "2026-12-01");
        var t2 = Exp(s, "cat_food", 2, "2026-12-01");
        Exp(s, "cat_food", 3, "2026-12-01");
        Core.DeleteTx(s, t1.Id);
        t1.UpdatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Core.DeleteTx(s, t2.Id);
        Assert.Equal(1, WafraService.Purge(s, new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal(2, s.Tx.Count);
        Assert.Equal(1, WafraService.Purge(s, DateTimeOffset.MaxValue));
        Assert.Single(s.Tx);
    }

    [Fact]
    public void ExportWithoutTombstonesForJsPrototype()
    {
        var s = Fresh();
        var t = Exp(s, "cat_food", 1, "2026-12-01");
        Exp(s, "cat_food", 2, "2026-12-01");
        Core.DeleteTx(s, t.Id);
        Assert.Contains(t.Id, Core.ExportJson(s));
        Assert.DoesNotContain(t.Id, Core.ExportJson(s, includeDeleted: false));
        Assert.Equal(2, s.Tx.Count);
    }

    [Fact]
    public void JsonRoundTripKeepsSyncFields()
    {
        var s = Fresh();
        var t = Exp(s, "cat_food", 1, "2026-12-01");
        Core.DeleteTx(s, t.Id);
        var back = WafraJson.DeserializeState(WafraJson.SerializeState(s))!;
        Assert.Equal((t.UpdatedAt, t.DeviceId, true), (back.Tx[0].UpdatedAt, back.Tx[0].DeviceId, back.Tx[0].Deleted));
        Assert.Equal(s.Settings.DeviceId, back.Settings.DeviceId);
        Assert.Null(back.Settings.HouseholdId);
    }
}

public class SessionTests : TestBase
{
    [Fact]
    public async Task LoadPostsDueAndSaves()
    {
        var store = new InMemoryWafraStore();
        var session = new WafraSession(store, Core);
        var changed = 0; session.Changed += () => changed++;
        await session.LoadAsync("en");
        Assert.Equal("en", session.State.Settings.Lang);
        await session.MutateAsync((c, s) => c.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_salary", Amount = 650, Freq = RecurrenceFreq.Monthly, Day = 1 }, D("2026-11-01")));
        var again = new WafraSession(store, Core);
        await again.LoadAsync();
        Assert.Equal(2, again.LastPosted.Count);
        Assert.Equal(2, (await store.LoadAsync())!.State.Tx.Count);
        Assert.True(changed >= 2);
    }
}
