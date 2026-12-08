using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>Regression tests for ChatGPT review #4 (docs/CODE-REVIEW.md, W38 and W40).</summary>
public sealed class Review4Tests : TestBase
{
    private static WafraState RoundTrip(WafraState s) => WafraService.Migrate(WafraJson.DeserializeState(Snap(s)));

    // ================================================================ W38
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void W38_ExistingOccurrenceAfterAGapDoesNotEndTheScheduleEarly(bool winnerIntoOther, bool reopenBetween)
    {
        // weekly (Tuesdays), 5 payments: Dec 1 posted on both devices, 4 left, next Dec 8
        var a = Fresh();
        var r = Core.AddRecurring(a, new RecurringInput { Type = TxType.Expense, CatId = "cat_loan", Amount = 20, Freq = RecurrenceFreq.Weekly, Day = 2,
            StartDate = D("2026-12-01"), RemainingCount = 5, WalletId = "w_bank" }, D("2026-12-01"));
        Core.PostDueRecurring(a, D("2026-12-01"));
        // W42 fixture: payday Dec 30, 1000 in the bank on Dec 1, no budgets (cashflow basis)
        Core.AddRecurring(a, new RecurringInput { Type = TxType.Income, CatId = "cat_salary", Amount = 700, Freq = RecurrenceFreq.Monthly, Day = 30,
            StartDate = D("2026-12-01"), WalletId = "w_bank" }, D("2026-12-01"));
        Inc(a, "cat_salary", 1000, "2026-12-01", "w_bank");
        foreach (var c in a.Categories) c.Budget = 0;
        var b = WafraJson.DeserializeState(Snap(a));
        b.Settings.DeviceId = "device-b";
        var coreB = new WafraService(Clock, TestVerifier);

        // B holds an already-posted Dec 15 (not Dec 8); A (the winner) edits the rule later and is still missing Dec 8
        coreB.AddTx(b, new TxInput { Id = "rec_" + r.Id + "_2026-12-15", Type = TxType.Expense, CatId = "cat_loan", Amount = 20, Date = D("2026-12-15"),
            WalletId = "w_bank", RecurringId = r.Id });
        Clock.Now = Clock.Now.AddMinutes(5);
        Core.UpdateRecurring(a, r.Id, new RecurringPatch { Note = "car" });

        WafraState target; WafraService core;
        if (winnerIntoOther) { coreB.MergeHousehold(b, Core.ExportJson(a)); target = b; core = coreB; }
        else { Core.MergeHousehold(a, coreB.ExportJson(b)); target = a; core = Core; }
        var m = WafraService.Find(target.Recurring, r.Id)!;
        Assert.Equal((D("2026-12-08"), (int?)3, "car"), (m.NextDate, m.RemainingCount, m.Note)); // the 15th charged once by the merge

        // W42: on Dec 7 (before catch-up) the reserve is 8th + 15th (posted, future-dated, not in the balance yet) + 22nd + 29th = 80
        var info = WafraService.SafeToSpend(target, D("2026-12-07"));
        Assert.Equal(("cashflow", D("2026-12-30"), 23, 980m, 80m), (info.Basis, info.NextIncome!.Value, info.Days, info.Spendable, info.UpcomingBills));
        Assert.Equal(39.130m, info.Amount); // (980 − 80) / 23, floored to the fils

        if (reopenBetween) target = RoundTrip(target);
        core.CatchUpRecurring(target, D("2026-12-16"));          // posts the 8th, passes the existing 15th for free
        if (reopenBetween) target = RoundTrip(target);
        core.CatchUpRecurring(target, D("2027-01-31"));
        if (reopenBetween) { target = RoundTrip(target); Assert.False(core.CatchUpRecurring(target, D("2027-01-31")).StateChanged); }

        var dates = target.Tx.Where(t => t.RecurringId == r.Id && !t.Deleted).Select(t => t.Date.ToIso()).OrderBy(x => x);
        Assert.Equal(new[] { "2026-12-01", "2026-12-08", "2026-12-15", "2026-12-22", "2026-12-29" }, dates);
        m = WafraService.Find(target.Recurring, r.Id)!;
        Assert.Equal(((int?)0, false), (m.RemainingCount, m.Active));
    }

    // ================================================================ W40
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void W40_LegacyAndCanonicalConfirmationsMergeToOne(bool newIntoOld, bool legacyIsNewer)
    {
        var a = Fresh();
        var fl = Core.AddRecurring(a, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 400, Freq = RecurrenceFreq.Monthly, Day = 9,
            Variable = true, StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        var b = WafraJson.DeserializeState(Snap(a));
        b.Settings.DeviceId = "device-new";
        var coreB = new WafraService(Clock, TestVerifier);
        var baseBalance = WafraService.WalletBalance(a, "w_bank");

        // old device: a check-in written by the previous build (random id), upgraded by Migrate (Tx.Occurrence = Dec 9)
        DateTimeOffset Stamp(int minutes) => new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero).AddMinutes(minutes);
        a.Tx.Add(new Tx { Id = "tx_legacy", Type = TxType.Income, Amount = 380, CatId = "cat_freelance", WalletId = "w_bank", Date = D("2026-12-09"),
            RecurringId = fl.Id, Source = TxSources.Manual, MemberId = a.Settings.CurrentMemberId, UpdatedAt = Stamp(legacyIsNewer ? 30 : 0), DeviceId = "old" });
        a = RoundTrip(a);
        Assert.Equal(D("2026-12-09"), a.Tx.Single(t => t.Id == "tx_legacy").Occurrence);
        // new device, offline: confirms the same occurrence with the canonical id
        var canon = coreB.LogVariableIncome(b, fl.Id, D("2026-12-09"), 400m, D("2026-12-10"));
        canon.UpdatedAt = Stamp(10);

        WafraState target, other; WafraService core, otherCore;
        if (newIntoOld) { (target, core, other, otherCore) = (a, Core, b, coreB); }
        else { (target, core, other, otherCore) = (b, coreB, a, Core); }
        core.MergeHousehold(target, otherCore.ExportJson(other));

        var live = WafraService.Live(target.Tx).Where(t => t.RecurringId == fl.Id).ToList();
        var kept = Assert.Single(live);
        Assert.Equal(WafraService.OccurrenceId(fl.Id, D("2026-12-09")), kept.Id);                 // the canonical id survives
        var (amount, date) = legacyIsNewer ? (380m, D("2026-12-09")) : (400m, D("2026-12-10")); // the newer receipt's data
        Assert.Equal((amount, date, (DateOnly?)D("2026-12-09")), (kept.Amount, kept.Date, kept.Occurrence));
        Assert.Equal(baseBalance + amount, WafraService.WalletBalance(target, "w_bank"));         // credited once
        Assert.True(target.Tx.Single(t => t.Id == "tx_legacy").Deleted);
        Assert.Empty(WafraService.VariableIncomeDue(target, D("2026-12-20")));

        // the resolution propagates back: the other device ends with the same single confirmation
        otherCore.MergeHousehold(other, core.ExportJson(target));
        var back = Assert.Single(WafraService.Live(other.Tx), t => t.RecurringId == fl.Id);
        Assert.Equal((kept.Id, amount), (back.Id, back.Amount));
        Assert.Equal(baseBalance + amount, WafraService.WalletBalance(other, "w_bank"));
        // merging again changes nothing
        core.MergeHousehold(target, otherCore.ExportJson(other));
        Assert.Equal(1, WafraService.Live(target.Tx).Count(t => t.RecurringId == fl.Id));
        Assert.Equal(baseBalance + amount, WafraService.WalletBalance(target, "w_bank"));
    }

    [Fact]
    public void W40_MigrateResolvesDuplicatesInOneLedgerButKeepsLegacyOnlyPairs()
    {
        var s = Fresh();
        var fl = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 400, Freq = RecurrenceFreq.Monthly, Day = 9,
            Variable = true, StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        Tx Legacy(string id, decimal amt, string date) => new()
        {
            Id = id, Type = TxType.Income, Amount = amt, CatId = "cat_freelance", WalletId = "w_bank", Date = D(date), RecurringId = fl.Id,
            Source = TxSources.Manual, MemberId = s.Settings.CurrentMemberId, UpdatedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), DeviceId = "old",
        };
        s.Tx.Add(Legacy("tx_l1", 100, "2026-11-12"));   // two old-build check-ins in November: kept (possibly two partial receipts)
        s.Tx.Add(Legacy("tx_l2", 150, "2026-11-20"));
        s.Tx.Add(Legacy("tx_l3", 380, "2026-12-09"));   // December: legacy + canonical → one
        Core.LogVariableIncome(s, fl.Id, D("2026-12-09"), 400m, D("2026-12-10"));
        var up = RoundTrip(s);
        Assert.Equal(new[] { "rec_" + fl.Id + "_2026-12-09", "tx_l1", "tx_l2" },
            WafraService.Live(up.Tx).Select(t => t.Id).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(Snap(up), Snap(RoundTrip(up))); // idempotent
    }

    // ================================================================ W43 (review 5)
    [Fact]
    public void W43_ReimportingTheSameBackupDoesNotUndoALaterLocalCorrection()
    {
        // the backup: a canonical receipt (10:10) plus a NEWER legacy duplicate (10:30) for the same occurrence, unreconciled
        var x = Fresh();
        x.Settings.DeviceId = "device-old";
        var fl = Core.AddRecurring(x, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 400, Freq = RecurrenceFreq.Monthly, Day = 9,
            Variable = true, StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        var canon = Core.LogVariableIncome(x, fl.Id, D("2026-12-09"), 400m, D("2026-12-10"));
        DateTimeOffset At(int min) => new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero).AddMinutes(min);
        canon.UpdatedAt = At(10);
        x.Tx.Add(new Tx { Id = "tx_legacy", Type = TxType.Income, Amount = 380, CatId = "cat_freelance", WalletId = "w_bank", Date = D("2026-12-09"),
            Occurrence = D("2026-12-09"), RecurringId = fl.Id, Source = TxSources.Manual, MemberId = x.Settings.CurrentMemberId, UpdatedAt = At(30), DeviceId = "device-old" });
        var backup = Core.ExportJson(x);

        var local = Fresh();
        var baseBalance = WafraService.WalletBalance(local, "w_bank");
        Core.ImportJson(local, backup);
        var id = WafraService.OccurrenceId(fl.Id, D("2026-12-09"));
        var kept = Assert.Single(WafraService.Live(local.Tx), t => t.RecurringId == fl.Id);
        Assert.Equal((id, 380m), (kept.Id, kept.Amount));                     // the newer legacy receipt's amount, on the canonical id
        Assert.Equal((At(30).AddTicks(1), WafraService.ReconcileDeviceIdFor(x.Tx.Single(t => t.Id == "tx_legacy"))), (kept.UpdatedAt, kept.DeviceId)); // derived, not the wall clock
        var firstVersion = (kept.UpdatedAt, kept.DeviceId);

        // the user corrects the amount locally, then imports the same untouched backup again the next day
        Core.LogVariableIncome(local, fl.Id, D("2026-12-09"), 390m, D("2026-12-10"));
        Clock.Today = Clock.Today.AddDays(1); Clock.Now = Clock.Now.AddDays(1);
        Core.ImportJson(local, backup);
        var after = Assert.Single(WafraService.Live(local.Tx), t => t.RecurringId == fl.Id);
        Assert.Equal((id, 390m), (after.Id, after.Amount));                   // the correction survives
        Assert.Equal(baseBalance + 390m, WafraService.WalletBalance(local, "w_bank"));

        // importing / merging the same document again is a no-op
        var snap = Snap(local);
        Core.ImportJson(local, backup);
        Core.MergeHousehold(local, backup);
        Assert.Equal(snap, Snap(local));
        // and two devices resolving the same backup independently produce identical records
        var other = Fresh(); Core.ImportJson(other, backup);
        var o = Assert.Single(WafraService.Live(other.Tx), t => t.RecurringId == fl.Id);
        Assert.Equal((firstVersion.UpdatedAt, firstVersion.DeviceId, 380m), (o.UpdatedAt, o.DeviceId, o.Amount));
    }
}
