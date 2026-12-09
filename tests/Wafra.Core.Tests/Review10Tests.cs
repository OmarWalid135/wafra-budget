using System.Text.Json.Nodes;
using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>Regression tests for ChatGPT review #10 (docs/CODE-REVIEW.md, W56): the merge format is versioned by hashSchema.</summary>
public sealed class Review10Tests : TestBase
{
    [Fact]
    public void W56_EveryExportCarriesTheHashSchema()
    {
        var s = Fresh();
        foreach (var json in new[] { Core.ExportJson(s), Core.ExportJson(s, includeDeleted: false) })
            Assert.Equal(WafraService.HashSchemaVersion, JsonNode.Parse(json)!["hashSchema"]!.GetValue<int>());
        Assert.Equal(2, WafraService.HashSchemaVersion);
        Assert.Contains(ErrorCodes.MergeVersion, ErrorCodes.All);
        Assert.Equal("err_merge_version", ErrorCodes.MergeVersion);
    }

    /// <summary>The 380/390 cross-build case: two ledgers with the same canonical receipt id and the same stamp but different
    /// amounts. Builds with different canonical forms could pick 380 on one phone and 390 on the other, so a household file of
    /// another (or unknown) hash schema is refused; restoring it as a backup is still allowed (an equal stamp takes the backup).</summary>
    [Fact]
    public void W56_OtherOrMissingHashSchema_RefusedForHouseholdMerge_AcceptedForRestore()
    {
        var x = Fresh();
        var fl = Core.AddRecurring(x, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 400, Freq = RecurrenceFreq.Monthly, Day = 9,
            Variable = true, StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        var id = Core.LogVariableIncome(x, fl.Id, D("2026-12-09"), 400m, D("2026-12-10")).Id;
        var stamp = new DateTimeOffset(2026, 12, 9, 10, 0, 1, TimeSpan.Zero);
        WafraState Device(string device, decimal amount)
        {
            var d = WafraService.Migrate(WafraJson.DeserializeState(Snap(x))!);
            d.Settings.DeviceId = device;
            var t = d.Tx.Single(t => t.Id == id);
            t.Amount = amount; t.UpdatedAt = stamp; t.DeviceId = "reconcile";
            return d;
        }
        var a = Device("dev-a", 380m);
        var b = Device("dev-b", 390m);
        var current = new WafraService(Clock).ExportJson(b);

        string WithSchema(int? schema)
        {
            var n = JsonNode.Parse(current)!.AsObject();
            if (schema is int v) n["hashSchema"] = v; else n.Remove("hashSchema");
            return n.ToJsonString();
        }
        foreach (var old in new[] { WithSchema(1), WithSchema(null), WithSchema(3) })
        {
            var before = Snap(a);
            var e = Assert.Throws<DomainException>(() => Core.MergeHousehold(a, old));
            Assert.Equal(ErrorCodes.MergeVersion, e.Code);
            Assert.Equal(before, Snap(a));                                         // nothing merged, nothing re-stamped

            var restored = WafraService.Migrate(WafraJson.DeserializeState(before)!);
            Core.ImportJson(restored, old);                                       // restore: any schema; equal stamp → backup wins
            Assert.Equal(390m, restored.Tx.Single(t => t.Id == id).Amount);
        }

        // the same file stamped with our schema merges, and both phones agree on the amount
        Core.MergeHousehold(a, current);
        new WafraService(Clock).MergeHousehold(b, Core.ExportJson(a));
        Assert.Equal(a.Tx.Single(t => t.Id == id).Amount, b.Tx.Single(t => t.Id == id).Amount);
        Assert.Equal(WafraService.WalletBalance(a, "w_bank"), WafraService.WalletBalance(b, "w_bank"));
    }
}
