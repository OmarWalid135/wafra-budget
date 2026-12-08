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

    // ================================================================ W33 (review 3)
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void W33_PhaseChangeMergeReconcilesByOccurrenceIdentity(bool bIntoA, bool winnerPostedFirstNewOccurrence)
    {
        // a 6-payment biweekly loan, both devices in sync after Nov 6 + Nov 20 (4 left, next Dec 4)
        var a = Fresh();
        var r = Core.AddRecurring(a, new RecurringInput { Type = TxType.Expense, CatId = "cat_loan", Amount = 100, Freq = RecurrenceFreq.Biweekly,
            Anchor = D("2026-11-06"), StartDate = D("2026-11-01"), RemainingCount = 6, WalletId = "w_bank" }, D("2026-11-01"));
        Core.PostDueRecurring(a, D("2026-11-21"));
        var b = WafraJson.DeserializeState(Snap(a));
        b.Settings.DeviceId = "device-b";
        var coreB = new WafraService(Clock, TestVerifier);

        Core.PostDueRecurring(a, D("2026-12-19"));            // A, old phase: Dec 4 and Dec 18 (Dec 18 is after B's change)
        Assert.Equal((int?)2, WafraService.Find(a.Recurring, r.Id)!.RemainingCount);
        Clock.Now = Clock.Now.AddMinutes(5);
        coreB.UpdateRecurring(b, r.Id, new RecurringPatch { Anchor = D("2026-12-11") }, D("2026-12-08")); // B moves the phase (wins LWW)
        if (winnerPostedFirstNewOccurrence) coreB.PostDueRecurring(b, D("2026-12-12")); // B posts Dec 11
        // else: B has not posted Dec 11 yet — A's later Dec 18 must not make the merge skip it (the review-3 gap)

        WafraState target; WafraService core;
        if (bIntoA) { Core.MergeHousehold(a, coreB.ExportJson(b)); target = a; core = Core; }
        else { coreB.MergeHousehold(b, Core.ExportJson(a)); target = b; core = coreB; }
        var m = WafraService.Find(target.Recurring, r.Id)!;
        Assert.Equal(D("2026-12-11"), m.Anchor);
        Assert.Equal(winnerPostedFirstNewOccurrence ? (D("2026-12-25"), (int?)1) : (D("2026-12-11"), (int?)2), (m.NextDate, m.RemainingCount));

        // idempotent: merging the same exports again changes nothing
        var snap = Snap(target);
        if (bIntoA) { Core.MergeHousehold(a, coreB.ExportJson(b)); Core.MergeHousehold(a, coreB.ExportJson(b)); }
        else { coreB.MergeHousehold(b, Core.ExportJson(a)); coreB.MergeHousehold(b, Core.ExportJson(a)); }
        Assert.Equal(snap, Snap(target));

        core.PostDueRecurring(target, D("2027-02-28"));
        var dates = target.Tx.Where(t => t.RecurringId == r.Id && !t.Deleted).Select(t => t.Date.ToIso()).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "2026-11-06", "2026-11-20", "2026-12-04", "2026-12-11", "2026-12-18", "2026-12-25" }, dates); // exactly 6
        m = WafraService.Find(target.Recurring, r.Id)!; // merges commit cloned records
        Assert.Equal(((int?)0, false), (m.RemainingCount, m.Active));
    }

    // ================================================================ W35 (review 3)
    [Theory]
    [InlineData("Arab Bank: JOD 25.000 debited from your account at KFC. Ref: 123456789", "123456789")]
    [InlineData("Purchase of JOD 10.000 at ZARA, Ref No. ab12cd34. Avl Bal JOD 500.000", "AB12CD34")]
    [InlineData("Txn ID 98765432: JOD 7.500 debited at UBER", "98765432")]
    [InlineData("Transaction no: TX-2026-0042 JOD 3.000 debited at CAREEM", "TX-2026-0042")]
    [InlineData("تم خصم 15.000 دينار من حسابك لدى سامح مول رقم المرجع 556677", "556677")]
    [InlineData("تم إيداع 200.000 دينار في حسابك. رقم العملية: 88990011", "88990011")]
    [InlineData("Transfer of JOD 45.000 to account 1234 completed", null)]
    [InlineData("تمت العملية بنجاح: خصم 5.000 دينار لدى مقهى", null)]
    [InlineData("JOD 9.000 debited at SHOP, please keep the reference for your records", null)]
    public void W35_ReferenceExtraction(string body, string? expected) => Assert.Equal(expected, SmsParser.Reference(body));

    [Fact]
    public void W35_ReferenceSeparatesIdenticalPaymentsAndForceSeparateWorksWithout()
    {
        var s = SmsState();
        const string t1 = "Arab Bank: JOD 25.000 debited from your account at KFC. Ref: 111111";
        const string t2 = "Arab Bank: JOD 25.000 debited from your account at KFC. Ref: 222222";
        var a = Core.IngestSms(s, "ArabBank", t1, Rx, CaptureOrigin.Shared);
        var b = Core.IngestSms(s, "ArabBank", t2, Rx, CaptureOrigin.Shared);
        Assert.Equal((SmsIngestStatuses.Pending, SmsIngestStatuses.Pending), (a.Status, b.Status)); // two genuine payments
        Assert.Equal(("111111", "222222"), (a.Capture!.Reference, b.Capture!.Reference));
        Assert.Equal(SmsParser.ReferenceFingerprint("ArabBank", "111111", 25m, "JOD"), a.Capture.Fingerprint);
        // the same reference reworded / pasted again → the same bank transaction
        var again = Core.IngestSms(s, "ArabBank", "KFC JOD 25.000 debited. Ref 111111", Rx.AddDays(1), CaptureOrigin.Pasted);
        Assert.Equal((SmsIngestStatuses.Duplicate, a.Capture.Id), (again.Status, again.ExistingCapture!.Id));

        // identical text without a reference: duplicate (showing the earlier capture) unless the user says "separate payment"
        var c1 = Core.IngestSms(s, "ArabBank", Carrefour, Rx, CaptureOrigin.Link).Capture!;
        var dup = Core.IngestSms(s, "ArabBank", Carrefour, Rx, CaptureOrigin.Link);
        Assert.Equal((SmsIngestStatuses.Duplicate, false, c1.Id), (dup.Status, dup.Changed, dup.ExistingCapture!.Id));
        var c2 = Core.IngestSms(s, "ArabBank", Carrefour, Rx, CaptureOrigin.Link, forceSeparate: true);
        Assert.Equal((SmsIngestStatuses.Pending, SmsParser.SeparateFingerprint(c1.Fingerprint, 2)), (c2.Status, c2.Capture!.Fingerprint));
        Assert.NotEqual(c1.Id, c2.Capture.Id);
        var c3 = Core.IngestSms(s, "ArabBank", Carrefour, Rx, CaptureOrigin.Link, forceSeparate: true).Capture!;
        Assert.Equal(SmsParser.SeparateFingerprint(c1.Fingerprint, 3), c3.Fingerprint);
        Assert.Equal(c1.Id, Core.IngestSms(s, "ArabBank", Carrefour, Rx, CaptureOrigin.Link).ExistingCapture!.Id);
        Assert.Equal(5, s.PendingCaptures.Count);
        Assert.Empty(s.Tx);

        // forceSeparate without an existing match is a normal ingest; deterministic across devices
        var other = SmsState();
        Core.IngestSms(other, "ArabBank", Carrefour, Rx, CaptureOrigin.Link);
        Assert.Equal(c2.Capture.Id, Core.IngestSms(other, "ArabBank", Carrefour, Rx, CaptureOrigin.Link, forceSeparate: true).Capture!.Id);
        Assert.Equal(SmsIngestStatuses.Pending, Core.IngestSms(SmsState(), "ArabBank", Carrefour, Rx, CaptureOrigin.Link, forceSeparate: true).Status);
    }

    // ================================================================ W21 remainder
    [Fact]
    public void W21_EntityVersionIsUpdatedAtAndDevice()
    {
        var s = Fresh();
        var t = Exp(s, "cat_food", 5, "2026-12-08", "w_cash");
        Assert.Equal((t.UpdatedAt, t.DeviceId), WafraService.EntityVersion(t));
        var copy = WafraJson.DeserializeState(Snap(s)).Tx[0];
        Assert.Equal(WafraService.EntityVersion(t), WafraService.EntityVersion(copy));
        copy.DeviceId = "device-b"; // same instant, another device → a different version
        Assert.NotEqual(WafraService.EntityVersion(t), WafraService.EntityVersion(copy));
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

    // ================================================================ W26 / W32 (review 3): check-ins are tied to an occurrence id
    [Fact]
    public void W32_LateCheckInClearsTheMondayItConfirmsOnce()
    {
        var s = Fresh();
        var wk = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 50, Freq = RecurrenceFreq.Weekly, Day = 1,
            Variable = true, StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        var friday = D("2026-12-11");
        Clock.Today = friday;
        var due = Assert.Single(WafraService.VariableIncomeDue(s, friday));
        Assert.Equal(D("2026-12-07"), due.Occurrence); // Monday
        var brief = Assert.Single(Core.TodayBriefing(s, friday), i => i.TitleKey == BriefingKeys.IncomeCheck);
        Assert.Equal("2026-12-07", brief.Params["occurrence"]);
        Assert.Equal("wafra://income/" + wk.Id + "?occurrence=2026-12-07", brief.Params["deepLink"]);
        var before = WafraService.WalletBalance(s, "w_bank");

        var tx = Core.LogVariableIncome(s, wk.Id, 40m);                               // legacy one-tap on Friday
        Assert.Equal(("rec_" + wk.Id + "_2026-12-07", friday), (tx.Id, tx.Date));      // Monday's id, booked Friday
        Assert.Equal(WafraService.OccurrenceId(wk.Id, D("2026-12-07")), tx.Id);
        Assert.True(WafraService.VariableIncomeReceived(s, wk, D("2026-12-07")));
        Assert.False(WafraService.VariableIncomeReceived(s, wk, D("2026-12-14")));
        Assert.Empty(WafraService.VariableIncomeDue(s, friday));
        Assert.Equal(D("2026-12-14"), Assert.Single(WafraService.VariableIncomeDue(s, D("2026-12-14"))).Occurrence); // next Monday stays due

        // confirming the same occurrence again (double tap / another device) never creates a second tx
        Assert.Same(tx, Core.LogVariableIncome(s, wk.Id, D("2026-12-07"), 40m, friday));
        var upd = Core.LogVariableIncome(s, wk.Id, D("2026-12-07"), 45m, friday);
        Assert.Equal(tx.Id, upd.Id);
        Assert.Single(s.Tx);
        Assert.Equal(before + 45m, WafraService.WalletBalance(s, "w_bank"));

        // off-schedule occurrence → err_date; a deleted check-in is due again and is restored under the same id
        Throws(ErrorCodes.Date, () => Core.LogVariableIncome(s, wk.Id, D("2026-12-08"), 10m));
        Core.DeleteTx(s, tx.Id);
        Assert.Single(WafraService.VariableIncomeDue(s, friday));
        Assert.Equal(tx.Id, Core.LogVariableIncome(s, wk.Id, D("2026-12-07"), 30m, friday).Id);
        Assert.Single(s.Tx);
        Assert.Equal(before + 30m, WafraService.WalletBalance(s, "w_bank"));
    }

    [Fact]
    public void W32_LegacyCheckInStillConfirmsItsOccurrenceAfterUpgrade()
    {
        var s = Fresh();
        var fl = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 400, Freq = RecurrenceFreq.Monthly, Day = 9,
            Variable = true, StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        var wk = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_business", Amount = 50, Freq = RecurrenceFreq.Weekly, Day = 1,
            Variable = true, StartDate = D("2026-11-01"), WalletId = "w_bank" }, D("2026-11-01"));
        // shapes written by the previous build: random id, RecurringId set, Source manual, no occurrence
        s.Tx.Add(new Tx { Id = "tx_legacy_fl", Type = TxType.Income, Amount = 380, CatId = "cat_freelance", WalletId = "w_bank", Date = D("2026-12-09"),
            RecurringId = fl.Id, Source = TxSources.Manual, MemberId = s.Settings.CurrentMemberId, UpdatedAt = Clock.Now, DeviceId = "old" });
        s.Tx.Add(new Tx { Id = "tx_legacy_wk", Type = TxType.Income, Amount = 40, CatId = "cat_business", WalletId = "w_bank", Date = D("2026-12-09"),
            RecurringId = wk.Id, Source = TxSources.Manual, MemberId = s.Settings.CurrentMemberId, UpdatedAt = Clock.Now, DeviceId = "old" });
        var json = Snap(s);
        Assert.DoesNotContain("\"occurrence\"", json);

        var up = WafraService.Migrate(WafraJson.DeserializeState(json));
        var legacy = up.Tx.Single(t => t.Id == "tx_legacy_fl");
        Assert.Equal((D("2026-12-09"), "old"), (legacy.Occurrence!.Value, legacy.DeviceId)); // filled without touching the version
        Assert.Equal(D("2026-12-07"), up.Tx.Single(t => t.Id == "tx_legacy_wk").Occurrence);     // Wednesday → nearest Monday
        var day = D("2026-12-10");
        Assert.Empty(WafraService.VariableIncomeDue(up, day));
        Assert.DoesNotContain(Core.TodayBriefing(up, day), b => b.TitleKey == BriefingKeys.IncomeCheck);
        up.Settings.Notifications!.Enabled = true;
        Assert.DoesNotContain(Core.NotificationPlan(up, new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.FromHours(3)), days: 3).Items,
            i => i.Kind == "income");
        // Migrate is idempotent; the next month is still asked
        Assert.Equal(Snap(up), Snap(WafraService.Migrate(WafraJson.DeserializeState(Snap(up)))));
        Assert.Equal(D("2027-01-09"), Assert.Single(WafraService.VariableIncomeDue(up, D("2027-01-10")), x => x.Rule.Id == fl.Id).Occurrence);

        // new check-ins record their occurrence too (round-trips as "occurrence")
        var t = Core.LogVariableIncome(up, fl.Id, D("2027-01-09"), 300m, D("2027-01-12"));
        Assert.Equal(D("2027-01-09"), t.Occurrence);
        Assert.Matches(@"""occurrence""\s*:\s*""2027-01-09""", Snap(up)); // indentation-agnostic
    }

    [Fact]
    public void W32_EarlyReceiptAndMonthlyLegacyMapping()
    {
        var s = Fresh();
        var wk = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 50, Freq = RecurrenceFreq.Weekly, Day = 1,
            Variable = true, StartDate = D("2026-11-01") }, D("2026-11-01"));
        Core.LogVariableIncome(s, wk.Id, D("2026-12-07"), 40m, D("2026-12-07"));
        // Monday already confirmed → a legacy check-in on Saturday is an early receipt for the next Monday
        Assert.Equal(WafraService.OccurrenceId(wk.Id, D("2026-12-14")), Core.LogVariableIncome(s, wk.Id, 20m, D("2026-12-12")).Id);
        Assert.Equal(2, s.Tx.Count);

        var mo = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_business", Amount = 300, Freq = RecurrenceFreq.Monthly, Day = 25,
            Variable = true, StartDate = D("2026-11-01") }, D("2026-11-01"));
        // Nov 25 occurrence, paid on Dec 2: clears November, December (Dec 25) stays open
        var t = Core.LogVariableIncome(s, mo.Id, 280m, D("2026-12-02"));
        Assert.Equal(WafraService.OccurrenceId(mo.Id, D("2026-11-25")), t.Id);
        Assert.False(WafraService.VariableIncomeReceived(s, mo, D("2026-12-25")));
    }

    // ================================================================ W27
    [Fact]
    public void W27_ExhaustedFiniteSourceIsNotNextIncome()
    {
        var s = Fresh();
        var last = Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_allowance", Amount = 200, Freq = RecurrenceFreq.Monthly, Day = 1,
            StartDate = D("2026-12-01"), RemainingCount = 1 }, D("2026-12-01"));
        // its only remaining occurrence (Dec 1) is an unposted backlog → no future payday from this source
        Assert.Equal(new[] { D("2026-12-01") }, WafraService.PendingOccurrences(s, last));
        Assert.Equal(("month", (DateOnly?)null), (WafraService.SafeToSpend(s, T).Basis, WafraService.SafeToSpend(s, T).NextIncome));
        Core.PostDueRecurring(s, T);
        Assert.False(last.Active);
        Assert.Empty(WafraService.PendingOccurrences(s, last));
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
        var s = Fresh();
        Core.AddRecurring(s, new RecurringInput { Type = TxType.Income, CatId = "cat_freelance", Amount = 300, Freq = RecurrenceFreq.Monthly, Day = 5,
            Variable = true, StartDate = D("2026-11-01") }, D("2026-11-01"));
        var store = new InMemoryWafraStore(s);
        var session = new WafraSession(store, Core);
        await session.LoadAsync();
        Assert.Empty(session.LastPosted);
        Assert.Equal(1, store.Saves);
        var again = new WafraSession(store, Core);
        await again.LoadAsync();
        Assert.Equal(1, store.Saves); // nothing changed → no save
    }
}
