using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>Regression tests for ChatGPT review #2 (docs/CODE-REVIEW.md, W16–W28 Core findings).</summary>
public sealed class Review2Tests : TestBase
{
    private static readonly DateTimeOffset Rx = new(2026, 12, 8, 15, 0, 0, TimeSpan.FromHours(3));
    private const string Carrefour = "Arab Bank: Purchase of JOD 12.500 at CARREFOUR CITY MALL with card ****1234 on 07/12/2026 14:32. Avl Bal JOD 1,234.560";

    private WafraState SmsState()
    {
        var s = Pro(Fresh());
        s.Settings.SmsCaptureEnabled = true;
        Core.AddSmsSender(s, "ArabBank", "Arab Bank", "w_bank");
        s.CaptureRules.Add(new CaptureRule { Id = "r_auto", MerchantPattern = "CARREFOUR CITY MALL", CatId = "cat_groceries", Mode = CaptureMode.Auto });
        return s;
    }

    // ================================================================ W16
    [Theory]
    [InlineData(CaptureOrigin.Shared)]
    [InlineData(CaptureOrigin.Pasted)]
    [InlineData(CaptureOrigin.Link)]
    public void W16_NonReceiverOriginsNeverPostAndDedupeWithoutTime(CaptureOrigin origin)
    {
        var s = SmsState();
        var r = Core.IngestSms(s, "ArabBank", Carrefour, Rx, origin);
        Assert.Equal((SmsIngestStatuses.Pending, (Tx?)null, "cat_groceries", origin), (r.Status, r.AutoTx, r.Capture!.SuggestedCatId, r.Capture.Origin));
        Assert.Empty(s.Tx);
        Assert.Equal("notif_capture_body", r.Notification!.BodyKey);
        Assert.False(r.Notification.Params.ContainsKey("undoLink"));

        // the same text again, minutes or days later (another link tap / paste) → duplicate
        Assert.Equal(SmsIngestStatuses.Duplicate, Core.IngestSms(s, "ArabBank", Carrefour, Rx.AddDays(2), origin).Status);
        Assert.Equal(SmsIngestStatuses.Duplicate, Core.IngestSms(s, " arabbank ", Carrefour + "  ", Rx.AddMinutes(1), origin).Status);
        Assert.Single(s.PendingCaptures);
        Assert.Equal(SmsParser.ContentFingerprint("ArabBank", Carrefour), r.Capture.Fingerprint);
    }

    [Fact]
    public void W16_OnlyTheReceiverAutoPostsAndNeedsTheAllowlist()
    {
        var s = SmsState();
        var rx = Core.IngestSms(s, "ArabBank", Carrefour, Rx, CaptureOrigin.Receiver);
        Assert.Equal((SmsIngestStatuses.AutoAdded, CaptureOrigin.Receiver), (rx.Status, rx.Capture!.Origin));
        // receiver keeps the time in its fingerprint: the same SMS received again later is a new message
        Assert.Equal(SmsIngestStatuses.AutoAdded, Core.IngestSms(s, "ArabBank", Carrefour, Rx.AddHours(1), CaptureOrigin.Receiver).Status);
        Assert.Equal(SmsIngestStatuses.IgnoredSender, Core.IngestSms(s, "Fake Bank", Carrefour, Rx, CaptureOrigin.Receiver).Status);

        // a link from an unknown sender is accepted for review only
        var link = Core.IngestSms(s, "Fake Bank", Carrefour.Replace("12.500", "99.000"), Rx, CaptureOrigin.Link);
        Assert.Equal((SmsIngestStatuses.Pending, WafraService.UnknownSender, (string?)null), (link.Status, link.Capture!.Sender, link.Capture.WalletId));

        // the legacy bool overload maps true → Shared (no auto-post), false → Receiver
        var shared = Core.IngestSms(s, "ArabBank", Carrefour.Replace("12.500", "7.000"), Rx, userShared: true);
        Assert.Equal((SmsIngestStatuses.Pending, CaptureOrigin.Shared), (shared.Status, shared.Capture!.Origin));
        Assert.Equal(SmsIngestStatuses.AutoAdded, Core.IngestSms(s, "ArabBank", Carrefour.Replace("12.500", "8.000"), Rx, false).Status);
    }

    // ================================================================ W17
    [Fact]
    public void W17_OneCanonicalTxIdPerCapture()
    {
        var s = SmsState();
        var auto = Core.IngestSms(s, "ArabBank", Carrefour, Rx, CaptureOrigin.Receiver);
        var capId = auto.Capture!.Id;
        Assert.Matches("^cap_[0-9a-f]{20}$", capId);
        Assert.Equal("tx_" + capId, auto.AutoTx!.Id);
        Assert.Matches("^tx_cap_[0-9a-f]{20}$", auto.AutoTx.Id); // no doubled prefix
        Assert.Equal(WafraService.CaptureTxId(capId), auto.AutoTx.Id);

        Core.UndoAutoCapture(s, auto.AutoTx.Id);
        var re = Core.ApproveCapture(s, capId, "cat_shopping", note: "gift");
        Assert.Equal(auto.AutoTx.Id, re.Tx.Id); // resurrected, not a new id
        Assert.Single(s.Tx);
        Assert.Equal(("cat_shopping", "gift", false), (re.Tx.CatId, re.Tx.Note, re.Tx.Deleted));
        Assert.Equal(-12.5m, WafraService.WalletBalance(s, "w_bank")); // one posting only

        var p = Core.IngestSms(s, "ArabBank", Carrefour, Rx.AddHours(2), CaptureOrigin.Link);
        Assert.Matches("^cap_[0-9a-f]{20}$", p.Capture!.Id);
        Assert.Equal("tx_" + p.Capture.Id, Core.ApproveCapture(s, p.Capture.Id, "cat_groceries").Tx.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void W17_BothDevicesApprovingOfflineMergeToOneTx(bool aIntoB)
    {
        var a = SmsState();
        var cap = Core.IngestSms(a, "ArabBank", Carrefour, Rx, CaptureOrigin.Link).Capture!;
        var b = WafraJson.DeserializeState(Snap(a));
        b.Settings.DeviceId = "device-b";
        var coreB = new WafraService(Clock, TestVerifier, () => true);

        Core.ApproveCapture(a, cap.Id, "cat_groceries");          // offline on A
        Clock.Now = Clock.Now.AddMinutes(5);
        coreB.ApproveCapture(b, cap.Id, "cat_shopping");          // offline on B, later
        var before = WafraService.WalletBalance(Fresh(), "w_bank");

        WafraState target;
        for (var round = 0; round < 2; round++) // merging the same export again is a no-op (idempotent)
        {
            if (aIntoB) coreB.MergeHousehold(b, Core.ExportJson(a));
            else Core.MergeHousehold(a, coreB.ExportJson(b));
        }
        target = aIntoB ? b : a;
        var live = WafraService.Live(target.Tx).Where(t => t.CaptureId == cap.Id).ToList();
        var tx = Assert.Single(live);
        Assert.Equal(WafraService.CaptureTxId(cap.Id), tx.Id);
        Assert.Matches("^tx_cap_[0-9a-f]{20}$", tx.Id);
        Assert.Equal("cat_shopping", tx.CatId); // newest edit wins
        Assert.Equal(before - 12.5m, WafraService.WalletBalance(target, "w_bank"));
        Assert.Equal(CaptureStatus.Approved, WafraService.Find(target.PendingCaptures, cap.Id)!.Status);
    }

    // ================================================================ W22
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void W22_MergeDoesNotMixBiweeklyPhaseAndCursor(bool bIntoA)
    {
        var a = Fresh();
        var r = Core.AddRecurring(a, new RecurringInput { Type = TxType.Income, CatId = "cat_salary", Amount = 300, Freq = RecurrenceFreq.Biweekly,
            Anchor = D("2026-11-06"), StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        Core.PostDueRecurring(a, D("2026-11-21"));                        // Nov 6, Nov 20 — both devices in sync
        var b = WafraJson.DeserializeState(Snap(a));
        b.Settings.DeviceId = "device-b";
        var coreB = new WafraService(Clock, TestVerifier);

        Core.PostDueRecurring(a, D("2026-12-05"));                        // A posts Dec 4 (old phase), cursor → Dec 18
        Clock.Now = Clock.Now.AddMinutes(5);
        coreB.UpdateRecurring(b, r.Id, new RecurringPatch { Anchor = D("2026-12-11") }, D("2026-12-05")); // B shifts the phase (newer)
        Assert.Equal(D("2026-12-11"), WafraService.Find(b.Recurring, r.Id)!.NextDate);

        WafraState target; WafraService core;
        if (bIntoA) { Core.MergeHousehold(a, coreB.ExportJson(b)); target = a; core = Core; }
        else { coreB.MergeHousehold(b, Core.ExportJson(a)); target = b; core = coreB; }
        var merged = WafraService.Find(target.Recurring, r.Id)!;
        Assert.Equal((D("2026-12-11"), D("2026-12-11")), (merged.Anchor!.Value, merged.NextDate)); // the winner's phase, after Dec 4
        core.PostDueRecurring(target, D("2026-12-26"));
        Assert.Equal(new[] { "2026-11-06", "2026-11-20", "2026-12-04", "2026-12-11", "2026-12-25" },
            target.Tx.Where(t => t.RecurringId == r.Id).Select(t => t.Date.ToIso()).OrderBy(x => x));
    }

    [Fact]
    public void W22_WinnerBehindOtherDevicesPostsSkipsThemAndCountsThem()
    {
        var a = Fresh();
        var r = Core.AddRecurring(a, new RecurringInput { Type = TxType.Expense, CatId = "cat_loan", Amount = 100, Freq = RecurrenceFreq.Monthly, Day = 5,
            StartDate = D("2026-10-01"), RemainingCount = 10, WalletId = "w_bank" }, D("2026-10-01"));
        var b = WafraJson.DeserializeState(Snap(a));
        b.Settings.DeviceId = "device-b";
        var coreB = new WafraService(Clock, TestVerifier);
        Core.PostDueRecurring(a, D("2026-12-08"));                        // A posts Oct, Nov, Dec → remaining 7, next Jan 5
        Clock.Now = Clock.Now.AddMinutes(5);
        coreB.UpdateRecurring(b, r.Id, new RecurringPatch { Amount = 120 }); // B edits the amount without having posted (newer)
        Core.MergeHousehold(a, coreB.ExportJson(b));
        var m = WafraService.Find(a.Recurring, r.Id)!;
        Assert.Equal((120m, D("2027-01-05"), (int?)7), (m.Amount, m.NextDate, m.RemainingCount));
        Assert.Empty(Core.PostDueRecurring(a, D("2026-12-08")));
    }

    // ================================================================ W25
    [Fact]
    public void W25_ReceivedAtIsConvertedToTheLedgerZone()
    {
        var amman = TimeZoneInfo.CreateCustomTimeZone("Test/Amman", TimeSpan.FromHours(3), "Amman", "Amman");
        var instant = new DateTimeOffset(2027, 2, 28, 21, 30, 0, TimeSpan.Zero); // 00:30 on Mar 1 in Amman
        const string body = "Arab Bank: JOD 5.000 debited at KFC";
        var p = SmsParser.Parse("ArabBank", body, instant, amman)!;
        Assert.Equal(new DateTimeOffset(2027, 3, 1, 0, 30, 0, TimeSpan.FromHours(3)), p.OccurredAt);
        Assert.Equal(new DateOnly(2027, 2, 28), DateOnly.FromDateTime(SmsParser.Parse("ArabBank", body, instant, TimeZoneInfo.Utc)!.OccurredAt.DateTime));
        Assert.Equal(SmsParser.Fingerprint("ArabBank", body, instant), p.Fingerprint); // fingerprint stays UTC-based

        Clock.LocalZone = amman;
        Clock.Today = new DateOnly(2027, 3, 1);
        var s = SmsState();
        s.CaptureRules[0].MerchantPattern = "KFC";
        var r = Core.IngestSms(s, "ArabBank", body, instant, CaptureOrigin.Receiver);
        Assert.Equal(new DateOnly(2027, 3, 1), r.AutoTx!.Date);
        Assert.Equal(new DateTime(2027, 3, 1, 0, 30, 0), r.Notification!.FireAt);
    }

    // ================================================================ W26
    [Fact]
    public void W26_VariablePeriodsDoNotOverlap()
    {
        var s = Fresh();
        var wk = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 50, Freq = RecurrenceFreq.Weekly, Day = 0,
            Variable = true, StartDate = D("2026-11-01") }, D("2026-11-01"));
        Assert.Equal((D("2026-12-03"), D("2026-12-09")), WafraService.VariablePeriod(wk, D("2026-12-06")));
        Assert.Equal((D("2026-12-10"), D("2026-12-16")), WafraService.VariablePeriod(wk, D("2026-12-13")));
        Core.LogVariableIncome(s, wk.Id, 40, D("2026-12-08"));
        Assert.True(WafraService.VariableIncomeReceived(s, wk, D("2026-12-06")));
        Assert.False(WafraService.VariableIncomeReceived(s, wk, D("2026-12-13"))); // one receipt clears exactly one check-in
        Assert.False(WafraService.VariableIncomeReceived(s, wk, D("2026-11-29")));

        var bw = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_business", Amount = 50, Freq = RecurrenceFreq.Biweekly,
            Anchor = D("2026-11-06"), Variable = true, StartDate = D("2026-11-01") }, D("2026-11-01"));
        var occ = WafraService.Occurrences(bw, D("2026-11-01"), D("2027-03-01")).ToList();
        for (var i = 0; i + 1 < occ.Count; i++)
            Assert.Equal(WafraService.VariablePeriod(bw, occ[i]).To.AddDays(1), WafraService.VariablePeriod(bw, occ[i + 1]).From); // contiguous, disjoint
        foreach (var d in Enumerable.Range(0, 120).Select(i => D("2026-11-05").AddDays(i)))
            Assert.Single(occ, o => { var (f, t) = WafraService.VariablePeriod(bw, o); return d >= f && d <= t; });
    }

    // ================================================================ W27
    [Fact]
    public void W27_ExhaustedFiniteSourceIsNotNextIncome()
    {
        var s = Fresh();
        var last = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_allowance", Amount = 200, Freq = RecurrenceFreq.Monthly, Day = 1,
            StartDate = D("2026-12-01"), RemainingCount = 1 }, D("2026-12-01"));
        // its only remaining occurrence (Dec 1) is an unposted backlog → no future payday from this source
        Assert.Equal(new[] { D("2026-12-01") }, WafraService.PendingOccurrences(last));
        Assert.Equal(("month", (DateOnly?)null), (WafraService.SafeToSpend(s, T).Basis, WafraService.SafeToSpend(s, T).NextIncome));
        Core.PostDueRecurring(s, T);
        Assert.False(last.Active);
        Assert.Empty(WafraService.PendingOccurrences(last));
        Assert.Equal("month", WafraService.SafeToSpend(s, T).Basis);

        // a finite bill is reserved only for its remaining occurrences
        Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_salary", Amount = 500, Freq = RecurrenceFreq.Monthly, Day = 1, StartDate = D("2027-03-01") }, T);
        Core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, CatId = "cat_loan", Amount = 40, Freq = RecurrenceFreq.Weekly, Day = 3, StartDate = T, RemainingCount = 2 }, T);
        var info = WafraService.SafeToSpend(s, T);
        Assert.Equal((D("2027-03-01"), 80m), (info.NextIncome!.Value, info.UpcomingBills));
    }

    // ================================================================ W28
    [Fact]
    public void W28_CatchUpReportsStateChangesWithoutPosts()
    {
        var s = Fresh();
        Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 300, Freq = RecurrenceFreq.Monthly, Day = 5,
            Variable = true, StartDate = D("2026-11-01") }, D("2026-11-01"));
        var run = Core.CatchUpRecurring(s, T);
        Assert.Equal((0, true), (run.PostedCount, run.StateChanged)); // cursor advanced (variable income is never posted)
        Assert.Equal((0, false), (Core.CatchUpRecurring(s, T).PostedCount, Core.CatchUpRecurring(s, T).StateChanged));

        var p = Fresh();
        var rule = Core.AddRecurring(p, new RecurringInput { Type = TxType.Expense, CatId = "cat_rent", Amount = 10, Freq = RecurrenceFreq.Monthly, Day = 1,
            StartDate = D("2026-12-01"), WalletId = "w_bank" }, D("2026-12-01"));
        Core.ArchiveWallet(p, "w_cash");
        p.Wallets.Single(w => w.Id == "w_bank").Deleted = true;
        var paused = Core.CatchUpRecurring(p, T);
        Assert.Equal((0, true, ErrorCodes.Wallet), (paused.PostedCount, paused.StateChanged, rule.PausedReason));
    }

    [Fact]
    public async Task W28_SessionSavesWhenOnlyTheCursorMoved()
    {
        var store = new InMemoryWafraStore();
        var s = Fresh();
        Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 300, Freq = RecurrenceFreq.Monthly, Day = 5,
            Variable = true, StartDate = D("2026-11-01") }, D("2026-11-01"));
        await store.SaveAsync(s);
        var session = new WafraSession(store, Core);
        await session.LoadAsync();
        Assert.Empty(session.LastPosted);
        Assert.Equal(2, store.Saves);
        var again = new WafraSession(store, Core);
        await again.LoadAsync();
        Assert.Equal(2, store.Saves); // nothing changed → no save
    }
}
