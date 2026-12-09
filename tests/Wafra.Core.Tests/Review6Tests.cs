using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>Regression tests for ChatGPT review #6 (docs/CODE-REVIEW.md, W44 and W45).</summary>
public sealed class Review6Tests : TestBase
{
    private static WafraState RoundTrip(WafraState s) => WafraService.Migrate(WafraJson.DeserializeState(Snap(s)));

    // ================================================================ W44
    private (WafraState S, Recurring Salary) SalaryOn20th()
    {
        var s = Fresh();
        foreach (var c in s.Categories) c.Budget = 0;
        Inc(s, "cat_salary", 1000, "2026-12-01", "w_bank");
        var r = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_salary", Amount = 700, Freq = RecurrenceFreq.Monthly, Day = 20,
            StartDate = D("2026-12-01"), WalletId = "w_bank" }, D("2026-12-01"));
        Assert.Equal(D("2026-12-20"), r.NextDate);
        return (s, r);
    }

    private Tx PostSalary(WafraState s, Recurring r, string occurrence, string date) =>
        Core.AddTx(s, new TxInput { Id = WafraService.OccurrenceId(r.Id, D(occurrence)), Type = TxType.Income, CatId = "cat_salary", Amount = 700,
            Date = D(date), WalletId = "w_bank", RecurringId = r.Id })!;

    [Fact]
    public void W44_DeletedUpcomingSalaryIsNotThePayday()
    {
        var (s, r) = SalaryOn20th();
        Assert.Equal(D("2026-12-20"), WafraService.SafeToSpend(s, D("2026-12-07")).NextIncome);

        // the Dec 20 salary was recorded (e.g. by another device) and then removed by the user; the cursor still points at Dec 20
        var tx = PostSalary(s, r, "2026-12-20", "2026-12-20");
        Core.DeleteTx(s, tx.Id);
        var occ = WafraService.UpcomingOccurrences(s, r).Take(2).ToList();
        Assert.Equal(new[] { WafraService.OccurrenceState.PostedDeleted, WafraService.OccurrenceState.Missing }, occ.Select(o => o.State));

        var info = WafraService.SafeToSpend(s, D("2026-12-07"));
        Assert.Equal((D("2027-01-20"), 44), (info.NextIncome!.Value, info.Days)); // the next valid payday, not the removed one
        Assert.Equal(Math.Floor(info.Spendable / 44m * 1000m) / 1000m, info.Amount);
        Assert.Empty(Core.PostDueRecurring(s, D("2026-12-21")));                  // the tombstone still prevents a re-post
    }

    [Fact]
    public void W44_LiveAdvancePostingUsesItsReceiptDate()
    {
        var (s, r) = SalaryOn20th();
        PostSalary(s, r, "2026-12-20", "2026-12-18");                            // salary for the 20th, paid early on the 18th
        Assert.Equal((D("2026-12-18"), 11), (WafraService.SafeToSpend(s, D("2026-12-07")).NextIncome!.Value, WafraService.SafeToSpend(s, D("2026-12-07")).Days));

        var (s2, r2) = SalaryOn20th();
        PostSalary(s2, r2, "2026-12-20", "2026-12-05");                          // already received (in the balance) → next is Jan 20
        var info = WafraService.SafeToSpend(s2, D("2026-12-07"));
        Assert.Equal((D("2027-01-20"), 1700m), (info.NextIncome!.Value, info.Spendable));
    }

    [Fact]
    public void W44_FutureReceiptOfALaterOccurrenceIsThePaydayEvenWhenAnEarlierOneIsMissing()
    {
        // Dec 7: the Dec 20 salary is still Missing, but January's salary was already posted with a Dec 18 receipt date
        var (s, r) = SalaryOn20th();
        PostSalary(s, r, "2027-01-20", "2026-12-18");
        var occ = WafraService.UpcomingOccurrences(s, r).Take(2).ToList();
        Assert.Equal(new[] { WafraService.OccurrenceState.Missing, WafraService.OccurrenceState.PostedLive }, occ.Select(o => o.State));
        var info = WafraService.SafeToSpend(s, D("2026-12-07"));
        Assert.Equal((D("2026-12-18"), 11), (info.NextIncome!.Value, info.Days));

        // a second fixed source whose next date is earlier still wins (min across every income rule)
        Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_salary", Amount = 50, Freq = RecurrenceFreq.Monthly, Day = 15,
            StartDate = D("2026-12-01"), WalletId = "w_bank" }, D("2026-12-01"));
        Assert.Equal(D("2026-12-15"), WafraService.SafeToSpend(s, D("2026-12-07")).NextIncome);
    }

    // ================================================================ W45
    [Fact]
    public void W45_DifferentReceiptsAtTheSameTickConvergeOnBothDevices()
    {
        var x = Fresh();
        var fl = Core.AddRecurring(x, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 400, Freq = RecurrenceFreq.Monthly, Day = 9,
            Variable = true, StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        DateTimeOffset At(int min) => new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero).AddMinutes(min);
        var canon = Core.LogVariableIncome(x, fl.Id, D("2026-12-09"), 400m, D("2026-12-10"));
        canon.UpdatedAt = At(0); canon.DeviceId = "dev-x";
        var baseBalance = WafraService.WalletBalance(Fresh(), "w_bank");

        WafraState Device(string device, string legacyId, decimal amount)
        {
            var d = WafraJson.DeserializeState(Snap(x));
            d.Settings.DeviceId = device;
            d.Tx.Add(new Tx { Id = legacyId, Type = TxType.Income, Amount = amount, CatId = "cat_freelance", WalletId = "w_bank", Date = D("2026-12-09"),
                Occurrence = D("2026-12-09"), RecurringId = fl.Id, Source = TxSources.Manual, MemberId = d.Settings.CurrentMemberId,
                UpdatedAt = At(10), DeviceId = device });                       // the SAME tick on both devices
            return RoundTrip(d);                                                 // each device reconciles independently on load
        }
        var a = Device("dev-a", "tx_legacy_a", 380m);
        var b = Device("dev-b", "tx_legacy_b", 390m);
        var id = WafraService.OccurrenceId(fl.Id, D("2026-12-09"));
        var ca = a.Tx.Single(t => t.Id == id); var cb = b.Tx.Single(t => t.Id == id);
        Assert.Equal((380m, 390m), (ca.Amount, cb.Amount));
        Assert.Equal(ca.UpdatedAt, cb.UpdatedAt);                                // equal timestamps …
        Assert.NotEqual(ca.DeviceId, cb.DeviceId);                               // … but distinct, deterministic tie-breakers
        Assert.StartsWith(WafraService.ReconcileDevicePrefix, ca.DeviceId);
        var expected = string.CompareOrdinal(ca.DeviceId, cb.DeviceId) > 0 ? 380m : 390m;

        var coreB = new WafraService(Clock);
        var exportA = Core.ExportJson(a); var exportB = coreB.ExportJson(b);    // exchanged simultaneously, both ways
        Core.MergeHousehold(a, exportB);
        coreB.MergeHousehold(b, exportA);
        foreach (var dev in new[] { a, b })
        {
            var live = Assert.Single(WafraService.Live(dev.Tx), t => t.RecurringId == fl.Id);
            Assert.Equal((id, expected), (live.Id, live.Amount));
            Assert.Equal(baseBalance + expected, WafraService.WalletBalance(dev, "w_bank"));
        }
        var fa = a.Tx.Single(t => t.Id == id); var fb = b.Tx.Single(t => t.Id == id);
        Assert.Equal((fa.Amount, fa.UpdatedAt, fa.DeviceId, fa.Date), (fb.Amount, fb.UpdatedAt, fb.DeviceId, fb.Date));

        // a further exchange changes nothing on either side
        var sa = Snap(a); var sb = Snap(b);
        Core.MergeHousehold(a, coreB.ExportJson(b));
        coreB.MergeHousehold(b, Core.ExportJson(a));
        Assert.Equal((sa, sb), (Snap(a), Snap(b)));
    }

    [Fact]
    public void W45_LegacyReconciledExportsWithEqualVersionsConvergeByContentHash()
    {
        // two exports reconciled by the OLD build: same canonical id, same ticks, legacy DeviceId "reconcile", different amounts
        var x = Fresh();
        var fl = Core.AddRecurring(x, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 400, Freq = RecurrenceFreq.Monthly, Day = 9,
            Variable = true, StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        var canon = Core.LogVariableIncome(x, fl.Id, D("2026-12-09"), 400m, D("2026-12-10"));
        var id = canon.Id;
        var at = new DateTimeOffset(2026, 12, 9, 10, 0, 1, TimeSpan.Zero);
        var baseBalance = WafraService.WalletBalance(Fresh(), "w_bank");
        WafraState Legacy(string device, decimal amount)
        {
            var d = WafraJson.DeserializeState(Snap(x))!;
            d.Settings.DeviceId = device;
            var t = d.Tx.Single(t => t.Id == id);
            t.Amount = amount; t.UpdatedAt = at; t.DeviceId = "reconcile";
            return RoundTrip(d);                                                   // loaded by the NEW build
        }
        var a = Legacy("dev-a", 380m);
        var b = Legacy("dev-b", 390m);
        var ta = a.Tx.Single(t => t.Id == id); var tb = b.Tx.Single(t => t.Id == id);
        Assert.Equal((at, "reconcile", at, "reconcile"), (ta.UpdatedAt, ta.DeviceId, tb.UpdatedAt, tb.DeviceId)); // equal versions
        Assert.NotEqual(WafraService.ContentHash(ta), WafraService.ContentHash(tb));
        var expected = string.CompareOrdinal(WafraService.ContentHash(ta), WafraService.ContentHash(tb)) > 0 ? 380m : 390m;
        Assert.Equal(expected == 380m ? 1 : -1, Math.Sign(WafraService.CompareVersion(ta, tb)));
        Assert.Equal(-WafraService.CompareVersion(ta, tb), WafraService.CompareVersion(tb, ta));   // antisymmetric

        var coreB = new WafraService(Clock);
        var exportA = Core.ExportJson(a); var exportB = coreB.ExportJson(b);       // exchanged simultaneously, both ways
        Core.MergeHousehold(a, exportB);
        coreB.MergeHousehold(b, exportA);
        var fa = a.Tx.Single(t => t.Id == id); var fb = b.Tx.Single(t => t.Id == id);
        Assert.Equal((expected, at, "reconcile"), (fa.Amount, fa.UpdatedAt, fa.DeviceId));
        Assert.Equal((fa.Amount, fa.UpdatedAt, fa.DeviceId, fa.Date), (fb.Amount, fb.UpdatedAt, fb.DeviceId, fb.Date));
        Assert.Equal(baseBalance + expected, WafraService.WalletBalance(a, "w_bank"));
        Assert.Equal(baseBalance + expected, WafraService.WalletBalance(b, "w_bank"));

        // equal content (equal version) is a no-op: CompareVersion is 0 and a further exchange changes nothing
        var copy = WafraJson.DeserializeState(Snap(a))!.Tx.Single(t => t.Id == id);
        Assert.Equal(0, WafraService.CompareVersion(copy, fa));
        var sa = Snap(a); var sb = Snap(b);
        Core.MergeHousehold(a, coreB.ExportJson(b));
        coreB.MergeHousehold(b, Core.ExportJson(a));
        Assert.Equal((sa, sb), (Snap(a), Snap(b)));
    }
}
