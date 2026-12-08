using System.Text.Json.Nodes;
using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>All SMS below are SYNTHETIC (invented merchants, names, numbers and balances); no real personal data.</summary>
public sealed class SmsTests : TestBase
{
    private static readonly DateTimeOffset Rx = new(2026, 12, 8, 15, 0, 0, TimeSpan.FromHours(3));

    // sender, body, amount, currency, direction (d/c), merchant, card, balance
    public static TheoryData<string, string, decimal, string, char, string?, string?, decimal?> Bank => new()
    {
        { "ArabBank", "Arab Bank: Purchase of JOD 12.500 at CARREFOUR CITY MALL with card ****1234 on 07/12/2026 14:32. Avl Bal JOD 1,234.560", 12.5m, "JOD", 'd', "CARREFOUR CITY MALL", "1234", 1234.56m },
        { "ArabBank", "البنك العربي: تم خصم مبلغ ١٥٫٧٥٠ د.أ من بطاقتك المنتهية بـ 5678 لدى سيفوي الشميساني بتاريخ ٠٨/١٢/٢٠٢٦. الرصيد المتاح ٩٨٠٫٢٥٠ د.أ", 15.75m, "JOD", 'd', "سيفوي الشميساني", "5678", 980.25m },
        { "HBTF", "HBTF: Cash withdrawal JOD 100.000 from ATM Sweifieh on 08-12-2026 10:05 card xx4321. Balance JOD 2,050.000", 100m, "JOD", 'd', null, "4321", 2050m },
        { "HBTF", "بنك الإسكان: تم إيداع راتب بقيمة 650.000 دينار في حسابك رقم ***789. رصيدك الحالي 1,450.500 دينار", 650m, "JOD", 'c', null, null, 1450.5m },
        { "BankAlEtihad", "Bank al Etihad: Your card ending 9876 was used for JOD 23.400 at ZARA - TAJ MALL on 06/12/26 19:45", 23.4m, "JOD", 'd', "ZARA - TAJ MALL", "9876", null },
        { "BankAlEtihad", "الاتحاد: عملية شراء بمبلغ 7.250 د.أ لدى مطعم ريم البوادي باستخدام البطاقة 2468 بتاريخ 2026-12-07", 7.25m, "JOD", 'd', "مطعم ريم البوادي", "2468", null },
        { "CAB", "CAB: Refund of JOD 18.000 from NOON.COM credited to your card ***1357 on 05/12/2026", 18m, "JOD", 'c', "NOON.COM", "1357", null },
        { "CAB", "القاهرة عمان: تم تحويل مبلغ 45.000 دينار الى متجر النخبة عبر كليك. الرصيد 300.000 دينار", 45m, "JOD", 'd', "متجر النخبة", null, 300m },
        { "JKB", "JKB: JOD 60.000 debited from your account for bill payment to ORANGE JORDAN on 08/12/2026. Bal: JOD 512.340", 60m, "JOD", 'd', "ORANGE JORDAN", null, 512.34m },
        { "JKB", "البنك الأردني الكويتي: تم إضافة 200.000 د.أ إلى حسابك من شركة الأمل للتجارة. الرصيد: 1,200.000 د.أ", 200m, "JOD", 'c', "شركة الأمل للتجارة", null, 1200m },
        { "CliQ", "CliQ: You have received JOD 25.000 from SAMI K via CliQ. Ref 88123", 25m, "JOD", 'c', "SAMI K", null, null },
        { "CliQ", "CliQ: JOD 15.500 sent to RANA S. on 08/12/2026 ref 99812", 15.5m, "JOD", 'd', "RANA S", null, null },
        { "CliQ", "كليك: تم استلام حوالة بقيمة ٣٠٫٠٠٠ دينار من خالد ع. عبر كليك", 30m, "JOD", 'c', "خالد ع", null, null },
        { "CliQ", "كليك: تم إرسال ١٢٫٠٠٠ د.أ إلى ليلى س. بنجاح", 12m, "JOD", 'd', "ليلى س", null, null },
        { "OrangeMoney", "Orange Money: You paid JOD 8.000 to UMNIAH SHOP. New balance JOD 42.000", 8m, "JOD", 'd', "UMNIAH SHOP", null, 42m },
        { "OrangeMoney", "أورنج موني: تم استلام 20.000 دينار من 0790000000. رصيد المحفظة 62.000 دينار", 20m, "JOD", 'c', null, null, 62m },
        { "ZainCash", "Zain Cash: Payment of JOD 3.750 to TALABAT successful. Balance JOD 10.250", 3.75m, "JOD", 'd', "TALABAT", null, 10.25m },
        { "ZainCash", "زين كاش: تم إيداع ٥٠ دينار في محفظتك. الرصيد ٧٥٫٥٠٠ دينار", 50m, "JOD", 'c', null, null, 75.5m },
        { "ArabBank", "البنك العربي: سحب نقدي ٤٠٫٠٠٠ د.أ من الصراف الآلي - عبدون بتاريخ ٠٧/١٢. الرصيد ٥٠٠٫٠٠٠ د.أ", 40m, "JOD", 'd', null, null, 500m },
        { "ArabBank", "Arab Bank: POS purchase USD 19.99 at NETFLIX.COM card ****1234 on 01/12/2026", 19.99m, "USD", 'd', "NETFLIX.COM", "1234", null },
        { "HBTF", "Housing Bank: Salary of JOD 720.000 has been credited to your account 0123***. Available balance JOD 1,010.000", 720m, "JOD", 'c', null, null, 1010m },
        { "BankAlEtihad", "بنك الاتحاد: تم استرداد مبلغ 9.990 د.أ من أمازون إلى بطاقتك 1122", 9.99m, "JOD", 'c', "أمازون", "1122", null },
        { "CAB", "CAB: Reversal of purchase JOD 5.000 at KFC credited to card ***2222", 5m, "JOD", 'c', "KFC", "2222", null },
        { "BankAlEtihad", "Etihad: JD 4.500 POS purchase at STARBUCKS ABDALI 2 on 08/12/2026 08:15", 4.5m, "JOD", 'd', "STARBUCKS ABDALI", null, null },
        { "ArabBank", "Arab Bank: JOD 1,250.000 debited for transfer to AL-NOOR REAL ESTATE on 02/12/2026", 1250m, "JOD", 'd', "AL-NOOR REAL ESTATE", null, null },
        { "HBTF", "الإسكان: تم خصم ١٬٥٠٠٫٠٠٠ د.أ قسط قرض من حسابك. الرصيد ٣٢٠٫٠٠٠ د.أ", 1500m, "JOD", 'd', null, null, 320m },
        { "JKB", "JKB: Your credit card ****4455 purchase of JOD 30.000 at IKEA on 03/12/2026", 30m, "JOD", 'd', "IKEA", "4455", null },
        { "ZainCash", "Zain Cash: JOD 2.000 sent to MOHAMMAD A. Balance JOD 8.250", 2m, "JOD", 'd', "MOHAMMAD A", null, 8.25m },
    };

    public static TheoryData<string, string> Ignored => new()
    {
        { "ArabBank", "Your OTP for purchase of JOD 25.000 at AMAZON is 482913. Do not share it." },
        { "ArabBank", "رمز التحقق الخاص بك هو ٤٥٨٢١٢ لعملية بقيمة 10.000 د.أ" },
        { "ArabBank", "عرض خاص من البنك العربي! احصل على خصم 20% عند الدفع ببطاقتك. اشترك الآن" },
        { "ZainCash", "Win up to JOD 1,000 cashback with Zain Cash! Limited offer" },
        { "HBTF", "Your new password has been set. If this wasn't you call 06-0000000" },
        { "ArabBank", "Arab Bank: Transaction of JOD 10.000 on card ****1234" },
        { "JKB", "Your account was debited with 25.000" },
        { "ArabBank", "Arab Bank: Successful login to Arabi Mobile on 08/12/2026" },
        { "CliQ", "CliQ: verification code 1234 for JOD 5.000 transfer" },
        { "HBTF", "" },
    };

    [Theory]
    [MemberData(nameof(Bank))]
    public void ParsesBankSms(string sender, string body, decimal amount, string currency, char dir, string? merchant, string? card, decimal? balance)
    {
        var p = SmsParser.Parse(sender, body, Rx);
        Assert.NotNull(p);
        Assert.Equal((amount, currency, dir == 'd' ? CaptureDirection.Debit : CaptureDirection.Credit), (p!.Amount, p.Currency, p.Direction));
        Assert.Equal(merchant, p.Merchant);
        Assert.Equal(card, p.CardLast4);
        Assert.Equal(balance, p.Balance);
        Assert.Equal(64, p.Fingerprint.Length);
        Assert.True(p.OccurredAt <= Rx.AddHours(1) && p.OccurredAt >= Rx.AddDays(-45));
    }

    [Theory]
    [MemberData(nameof(Ignored))]
    public void IgnoresOtpMarketingAndUnclearSms(string sender, string body) => Assert.Null(SmsParser.Parse(sender, body, Rx));

    [Fact]
    public void ParsesDatesAndFingerprints()
    {
        var off = TimeSpan.FromHours(3);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 14, 32, 0, off), SmsParser.Parse("ArabBank", Bank_(0), Rx)!.OccurredAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 19, 45, 0, off), SmsParser.Parse("x", Bank_(4), Rx)!.OccurredAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 12, 0, 0, off), SmsParser.Parse("x", Bank_(5), Rx)!.OccurredAt); // date only
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 12, 0, 0, off), SmsParser.Parse("x", Bank_(18), Rx)!.OccurredAt); // dd/MM, no year
        Assert.Equal(Rx, SmsParser.Parse("x", "CliQ: You have received JOD 25.000 from SAMI K via CliQ", Rx)!.OccurredAt); // no date
        Assert.Equal(Rx, SmsParser.Parse("x", "JOD 5.000 debited on 01/01/2025", Rx)!.OccurredAt); // implausibly old → receive time
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 14, 5, 0, off), SmsParser.Parse("x", "JOD 5.000 debited 02:05 pm", Rx)!.OccurredAt);

        var f = SmsParser.Fingerprint("ArabBank", "x", Rx);
        Assert.Equal(f, SmsParser.Fingerprint("  arabbank ", "x", Rx));
        Assert.Equal(f, SmsParser.Fingerprint("ArabBank", "x", Rx.ToUniversalTime()));
        Assert.NotEqual(f, SmsParser.Fingerprint("ArabBank", "x ", Rx));
        Assert.NotEqual(f, SmsParser.Fingerprint("ArabBank", "x", Rx.AddSeconds(1)));
        Assert.Matches("^[0-9a-f]{64}$", f);
    }

    private static string Bank_(int i) => (string)Bank.ElementAt(i)[1];

    [Fact]
    public void NormalizesMerchantsAndSenders()
    {
        Assert.Equal("CARREFOUR CITY MALL", SmsParser.NormalizeMerchant("Carrefour  City Mall 2"));
        Assert.Equal("CARREFOUR", SmsParser.NormalizeMerchant("CARREFOUR - MECCA MALL"));
        Assert.Equal("STARBUCKS", SmsParser.NormalizeMerchant(" starbucks #123 AMMAN JO "));
        Assert.Equal("سيفوي", SmsParser.NormalizeMerchant("سيفوي فرع الشميساني"));
        Assert.Equal("NOON COM", SmsParser.NormalizeMerchant("NOON.COM"));
        Assert.Equal("", SmsParser.NormalizeMerchant(null));
        Assert.Equal("arab bank", WafraService.NormalizeSender("  Arab   Bank "));
        Assert.Equal("", WafraService.NormalizeSender(null));
    }

    // ================================================================ ingest / approve / rules
    private WafraState SmsState()
    {
        var s = Pro(Fresh());
        s.Settings.SmsCaptureEnabled = true;
        Core.AddSmsSender(s, "ArabBank", "Arab Bank", "w_bank");
        return s;
    }

    private const string Carrefour = "Arab Bank: Purchase of JOD 12.500 at CARREFOUR CITY MALL with card ****1234 on 07/12/2026 14:32. Avl Bal JOD 1,234.560";

    [Fact]
    public void AllowlistAndIgnoredStatuses()
    {
        var s = SmsState();
        Assert.Equal(new[] { "arabbank" }, WafraService.SmsAllowlist(s));
        var snap = Snap(s);
        var r = Core.IngestSms(s, "Unknown Shop", Carrefour, Rx);
        Assert.Equal((SmsIngestStatuses.IgnoredSender, false, (NotificationItem?)null), (r.Status, r.Changed, r.Notification));
        Assert.Equal(SmsIngestStatuses.IgnoredUnparsed, Core.IngestSms(s, "arabbank", "Your OTP is 1234 for JOD 5.000", Rx).Status);
        Assert.Equal(snap, Snap(s));

        s.Settings.SmsCaptureEnabled = false;
        Assert.Empty(WafraService.SmsAllowlist(s));
        Assert.Equal(SmsIngestStatuses.IgnoredSender, Core.IngestSms(s, "ArabBank", Carrefour, Rx).Status);
        s.Settings.SmsCaptureEnabled = true;
        Core.UpdateSmsSender(s, s.SmsSenders[0].Id, enabled: false);
        Assert.Equal(SmsIngestStatuses.IgnoredSender, Core.IngestSms(s, "ArabBank", Carrefour, Rx).Status);
        Assert.Empty(WafraService.SmsAllowlist(s));
        Throws(ErrorCodes.Wallet, () => Core.AddSmsSender(s, "HBTF", null, "nope"));
        Throws(ErrorCodes.Capture, () => Core.AddSmsSender(s, "  ", null, "w_bank"));
        Assert.Equal(s.SmsSenders[0].Id, Core.AddSmsSender(s, " arabbank ", null, "w_cash").Id); // same normalized sender → update
        Assert.Single(s.SmsSenders);
    }

    [Fact]
    public void PendingCaptureDedupeAndNoRawText()
    {
        var s = SmsState();
        var r = Core.IngestSms(s, "ArabBank", Carrefour, Rx);
        Assert.Equal((SmsIngestStatuses.Pending, true), (r.Status, r.Changed));
        var c = r.Capture!;
        Assert.Equal(("w_bank", 12.5m, "JOD", CaptureDirection.Debit, "CARREFOUR CITY MALL", "1234", CaptureStatus.Pending),
            (c.WalletId, c.Amount, c.Currency, c.Direction, c.Merchant, c.CardLast4, c.Status));
        Assert.Null(c.SuggestedCatId);
        var n = r.Notification!;
        Assert.Equal(("capture", "notif_capture_title", "notif_capture_body", "wafra://capture/" + c.Id, "capture:" + c.Id),
            (n.Kind, n.TitleKey, n.BodyKey, n.DeepLink, n.Key));
        Assert.Equal((12.5m, "JOD", "Arab Bank", "CARREFOUR CITY MALL"), ((decimal)n.Params["amount"]!, n.Params["currency"], n.Params["sender"], n.Params["merchant"]));
        Assert.Equal(WafraService.NotificationId(n.Key), n.Id);

        var dup = Core.IngestSms(s, "ArabBank", Carrefour, Rx);
        Assert.Equal((SmsIngestStatuses.Duplicate, false, (NotificationItem?)null), (dup.Status, dup.Changed, dup.Notification));
        Assert.Single(s.PendingCaptures);
        Assert.DoesNotContain("Avl Bal", Snap(s)); // the raw SMS text is never persisted
        Assert.DoesNotContain("Purchase of", Snap(s));
        Assert.Equal(new[] { c.Id }, WafraService.PendingCaptureInbox(s).Select(x => x.Id));

        s.Settings.Notifications!.Captures = false;
        Assert.Null(Core.IngestSms(s, "ArabBank", Carrefour, Rx.AddMinutes(1)).Notification);
    }

    [Fact]
    public void ApproveRememberAskThenAutoAndUndo()
    {
        var s = SmsState();
        var c = Core.IngestSms(s, "ArabBank", Carrefour, Rx).Capture!;
        var ap = Core.ApproveCapture(s, c.Id, "cat_groceries", rememberMode: CaptureMode.Ask);
        Assert.Equal((TxType.Expense, 12.5m, "w_bank", "CARREFOUR CITY MALL", D("2026-12-07"), "sms", c.Id),
            (ap.Tx.Type, ap.Tx.Amount, ap.Tx.WalletId, ap.Tx.Note, ap.Tx.Date, ap.Tx.Source, ap.Tx.CaptureId));
        Assert.Equal((CaptureStatus.Approved, ap.Tx.Id), (c.Status, c.TxId));
        var rule = ap.Rule!;
        Assert.Equal(("CARREFOUR CITY MALL", "cat_groceries", CaptureMode.Ask, (string?)null), (rule.MerchantPattern, rule.CatId, rule.Mode, rule.Sender));
        Throws(ErrorCodes.Capture, () => Core.ApproveCapture(s, c.Id, "cat_groceries"));

        // ask rule: next SMS from the same merchant (another branch number) is pending with the suggestion
        var r2 = Core.IngestSms(s, "arab bank".Replace(" ", ""), Carrefour.Replace("CITY MALL", "CITY MALL 2"), Rx.AddHours(1));
        Assert.Equal((SmsIngestStatuses.Pending, "cat_groceries", rule.Id), (r2.Status, r2.Capture!.SuggestedCatId, r2.Capture.RuleId));

        // remember as auto → the following one is added immediately, with undo
        var ap2 = Core.ApproveCapture(s, r2.Capture.Id, "cat_groceries", rememberMode: CaptureMode.Auto);
        Assert.Equal(rule.Id, ap2.Rule!.Id);
        Assert.Single(s.CaptureRules);
        var r3 = Core.IngestSms(s, "ArabBank", Carrefour.Replace("12.500", "30.000"), Rx.AddHours(2));
        Assert.Equal(SmsIngestStatuses.AutoAdded, r3.Status);
        var tx = r3.AutoTx!;
        Assert.Equal((30m, "cat_groceries", "sms", r3.Capture!.Id, CaptureStatus.Auto), (tx.Amount, tx.CatId, tx.Source, tx.CaptureId, r3.Capture.Status));
        Assert.Equal(("notif_capture_auto_body", "wafra://undo-capture/" + tx.Id), (r3.Notification!.BodyKey, r3.Notification.Params["undoLink"]));

        var back = Core.UndoAutoCapture(s, tx.Id)!;
        Assert.Equal((CaptureStatus.Pending, (string?)null), (back.Status, back.TxId));
        Assert.True(WafraService.FindAny(s.Tx, tx.Id)!.Deleted);
        Assert.Null(Core.UndoAutoCapture(s, tx.Id));
        Assert.Null(Core.UndoAutoCapture(s, ap.Tx.Id)); // approved (not auto) captures cannot be "undone"
        var ap3 = Core.ApproveCapture(s, back.Id, "cat_shopping", note: "gifts");
        Assert.Equal(("gifts", "cat_shopping"), (ap3.Tx.Note, ap3.Tx.CatId));

        Assert.True(Core.DismissCapture(s, Core.IngestSms(s, "ArabBank", Carrefour, Rx.AddHours(3)).Capture is { } x && x.Status == CaptureStatus.Auto
            ? Core.UndoAutoCapture(s, x.TxId!)!.Id : ""));
        Core.UpdateCaptureRule(s, rule.Id, mode: CaptureMode.Ask);
        Assert.True(Core.DeleteCaptureRule(s, rule.Id));
        Assert.Null(WafraService.BestCaptureRule(s, "ArabBank", "CARREFOUR CITY MALL", CaptureDirection.Debit));
    }

    [Fact]
    public void RulesRespectDirectionSenderAndCurrency()
    {
        var s = SmsState();
        s.CaptureRules.Add(new CaptureRule { Id = "r1", MerchantPattern = "CARREFOUR", Match = CaptureMatch.Contains, CatId = "cat_groceries", Mode = CaptureMode.Auto });
        s.CaptureRules.Add(new CaptureRule { Id = "r2", Sender = "ArabBank", MerchantPattern = "CARREFOUR CITY MALL", CatId = "cat_shopping", Mode = CaptureMode.Ask });
        s.CaptureRules.Add(new CaptureRule { Id = "r3", MerchantPattern = "CARREFOUR CITY MALL", CatId = "cat_salary", Mode = CaptureMode.Auto });
        Assert.Equal("r2", WafraService.BestCaptureRule(s, "arabbank", "Carrefour City Mall 3", CaptureDirection.Debit)!.Id);
        Assert.Equal("r1", WafraService.BestCaptureRule(s, "HBTF", "CARREFOUR CITY MALL", CaptureDirection.Debit)!.Id);
        Assert.Equal("r3", WafraService.BestCaptureRule(s, "HBTF", "CARREFOUR CITY MALL", CaptureDirection.Credit)!.Id);
        Assert.Null(WafraService.BestCaptureRule(s, "HBTF", null, CaptureDirection.Debit));

        // foreign currency never auto-adds; approving it needs the converted amount
        s.CaptureRules.RemoveAll(r => r.Id != "r1");
        var usd = Core.IngestSms(s, "ArabBank", "Arab Bank: POS purchase USD 19.99 at CARREFOUR ONLINE card ****1234 on 01/12/2026", Rx);
        Assert.Equal((SmsIngestStatuses.Pending, "USD"), (usd.Status, usd.Capture!.Currency));
        Throws(ErrorCodes.Currency, () => Core.ApproveCapture(s, usd.Capture.Id, "cat_groceries"));
        Assert.Equal(14.18m, Core.ApproveCapture(s, usd.Capture.Id, "cat_groceries", amount: 14.18m).Tx.Amount);
        Throws(ErrorCodes.Category, () => Core.ApproveCapture(s, Core.IngestSms(s, "ArabBank", "CliQ: You have received JOD 25.000 from SAMI K via CliQ", Rx).Capture!.Id, "cat_groceries"));
    }

    [Fact]
    public void UserSharedSmsSkipsAllowlist()
    {
        var s = Fresh();
        var r = Core.IngestSms(s, null, "Zain Cash: Payment of JOD 3.750 to TALABAT successful. Balance JOD 10.250", Rx, userShared: true);
        Assert.Equal((SmsIngestStatuses.Pending, WafraService.UnknownSender, (string?)null), (r.Status, r.Capture!.Sender, r.Capture.WalletId));
        var tx = Core.ApproveCapture(s, r.Capture.Id, "cat_food", walletId: "w_cash").Tx;
        Assert.Equal("w_cash", tx.WalletId);
        var r2 = Core.IngestSms(s, "SomeShop", "Zain Cash: Payment of JOD 1.000 to TALABAT successful.", Rx, userShared: true);
        Assert.Equal(WafraService.UnknownSender, r2.Capture!.Sender);
        Assert.Equal(SmsIngestStatuses.IgnoredUnparsed, Core.IngestSms(s, null, "hello", Rx, userShared: true).Status);
        // without userShared the allowlist applies
        Assert.Equal(SmsIngestStatuses.IgnoredSender, Core.IngestSms(s, null, "Zain Cash: Payment of JOD 9.000 to X successful.", Rx).Status);
    }

    [Fact]
    public void TxSourceDefaultsAndValidation()
    {
        var s = Pro(Fresh());
        Assert.Equal("manual", Exp(s, "cat_food", 1, "2026-12-08").Source);
        Core.AddRecurring(s, new RecurringInput { Type = TxType.Expense, CatId = "cat_rent", Amount = 5, Freq = RecurrenceFreq.Monthly, Day = 1, StartDate = D("2026-12-01") }, D("2026-12-01"));
        Core.PostDueRecurring(s, T);
        Assert.Equal("recurring", s.Tx.Single(t => t.RecurringId is not null).Source);
        Assert.Equal("mcp", Core.AddTx(s, new TxInput { Type = TxType.Expense, CatId = "cat_food", Amount = 1, Source = "mcp" })!.Source);
        Throws(ErrorCodes.Type, () => Core.AddTx(s, new TxInput { Type = TxType.Expense, CatId = "cat_food", Amount = 1, Source = "bogus" }));
    }

    [Fact]
    public void ImportAndHouseholdMergeCoverSmsCollections()
    {
        var a = SmsState();
        var c = Core.IngestSms(a, "ArabBank", Carrefour, Rx).Capture!;
        Core.ApproveCapture(a, c.Id, "cat_groceries", rememberMode: CaptureMode.Auto);
        var backup = Core.ExportJson(a);

        var b = Fresh();
        var res = Core.ImportJson(b, backup);
        Assert.True(res.Added > 0);
        Assert.Single(b.SmsSenders); Assert.Single(b.PendingCaptures); Assert.Single(b.CaptureRules);
        Assert.Equal("sms", b.Tx.Single(t => t.CaptureId == c.Id).Source);
        Assert.Equal(Snap(b), Snap(WafraService.Migrate(WafraJson.DeserializeState(Snap(b)))));

        // LWW: a newer dismissal / rule change on device A propagates to B
        Clock.Now = Clock.Now.AddMinutes(5);
        Core.UpdateCaptureRule(a, a.CaptureRules[0].Id, mode: CaptureMode.Ask);
        Core.MergeHousehold(b, Core.ExportJson(a));
        Assert.Equal(CaptureMode.Ask, b.CaptureRules[0].Mode);

        // validation
        void Bad(Action<JsonObject> edit, string detail)
        {
            var node = JsonNode.Parse(backup)!;
            edit(node["state"]!.AsObject());
            var e = Assert.Throws<DomainException>(() => Core.ImportJson(Fresh(), node.ToJsonString()));
            Assert.Equal((ErrorCodes.Backup, detail), (e.Code, e.Detail));
        }
        Bad(st => st["smsSenders"]![0]!["walletId"] = "nope", "smsSenders[0]");
        Bad(st => st["pendingCaptures"]![0]!["amount"] = -1, "pendingCaptures[0]");
        Bad(st => st["pendingCaptures"]![0]!["currency"] = "XXX", "pendingCaptures[0]");
        Bad(st => st["pendingCaptures"]![0]!["txId"] = "nope", "pendingCaptures[0]");
        Bad(st => st["captureRules"]![0]!["catId"] = "nope", "captureRules[0]");
        Bad(st => st["captureRules"]![0]!["merchantPattern"] = "", "captureRules[0]");
        Bad(st => st["tx"]![0]!["source"] = "bogus", "tx[0]");
        Bad(st => st["captureRules"]!.AsArray().Add(st["captureRules"]![0]!.DeepClone()), "captureRules[1] duplicate id");
        Bad(st => st["pendingCaptures"] = 5, "pendingCaptures");

        // purge + export without tombstones
        Core.DeleteCaptureRule(a, a.CaptureRules[0].Id);
        Assert.DoesNotContain("captureRules\": [\n      {", Core.ExportJson(a, includeDeleted: false).Replace("\r", ""));
        Assert.Equal(1, WafraService.Purge(a, DateTimeOffset.MaxValue));
    }
}
