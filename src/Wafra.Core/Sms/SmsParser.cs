using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Wafra.Core;

/// <summary>Fields parsed from one bank SMS. The raw text is not kept.</summary>
public sealed record ParsedSms(decimal Amount, string Currency, CaptureDirection Direction, string? Merchant, string? CardLast4,
    decimal? Balance, DateTimeOffset OccurredAt, string Fingerprint)
{
    /// <summary>Bank reference / transaction number (uppercase) when the template has one (W35), else null.</summary>
    public string? Reference { get; init; }
}

/// <summary>
/// Pure, on-device bank SMS parser (Arabic + English templates). Never guesses: anything without a clear amount+currency and a
/// clear debit/credit direction returns null, and OTP / verification / marketing messages are ignored.
/// Handles Arabic-Indic digits, ٫ (decimal) and ٬ / , (thousands), JOD / JD / د.أ / دينار and USD / $ / دولار.
/// </summary>
public static partial class SmsParser
{
    // ---------------------------------------------------------------- text preparation
    /// <summary>ASCII digits, '.' for ٫, ',' for ٬ and ، , bidi/zero-width marks and tatweel removed, whitespace collapsed.</summary>
    public static string NormalizeText(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            int c = ch;
            if (c is >= 0x0660 and <= 0x0669) sb.Append((char)('0' + c - 0x0660));
            else if (c is >= 0x06F0 and <= 0x06F9) sb.Append((char)('0' + c - 0x06F0));
            else if (c == 0x066B) sb.Append('.');
            else if (c is 0x066C or 0x060C) sb.Append(',');
            else if (c is (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069) or 0x061C or 0x0640 or 0xFEFF) continue;
            else if (char.IsWhiteSpace(ch)) sb.Append(' ');
            else sb.Append(ch);
        }
        return Spaces().Replace(sb.ToString(), " ").Trim();
    }

    /// <summary>Same length as the input: lowercase, Arabic letter variants folded (أإآ→ا, ة→ه, ى→ي), so match positions map back 1:1.</summary>
    private static string Fold(string s)
    {
        var a = s.ToCharArray();
        for (var i = 0; i < a.Length; i++)
            a[i] = a[i] switch
            {
                'أ' or 'إ' or 'آ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                _ => char.ToLowerInvariant(a[i]),
            };
        return new string(a);
    }

    /// <summary>Blanks phrases that contain direction words but describe a card type ("debit card", "credit card", "بطاقة ائتمان").</summary>
    private static string MaskCardTypes(string folded) =>
        CardTypes().Replace(folded, m => new string(' ', m.Length));

    // ---------------------------------------------------------------- regexes (applied to folded text)
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    [GeneratedRegex(@"(?<![a-z])(otp|one[ -]time|verification|verify|passcode|password|pin|code|offer|offers|promo|promotion|win|discount code)(?![a-z])" +
        @"|رمز|كلمه المرور|كلمه السر|التحقق|(?<!\p{L})(عرض|العرض|عروض|العروض|اربح)(?!\p{L})|لا تشارك")]
    private static partial Regex IgnoreRe();

    [GeneratedRegex(@"(debit|credit|prepaid)\s+card|بطاقه\s+(الائتمان|ائتمان|ائتمانيه)|البطاقه\s+الائتمانيه")]
    private static partial Regex CardTypes();

    private const string Cur = @"(?<![a-z])(?:jod|jd|usd|us\$)(?![a-z])|\$|د\.\s?ا(?!\p{L})|دينار(?: اردني)?|دنانير|دولار(?: امريكي)?";
    private const string Num = @"(?<![\d.,])(?:\d{1,3}(?:,\d{3})+(?:\.\d{1,3})?|\d+(?:\.\d{1,3})?)(?![\d]|,\d|\.\d)";

    [GeneratedRegex(@"(?<c1>" + Cur + @")\s*:?\s*(?<n1>" + Num + @")|(?<n2>" + Num + @")\s*(?<c2>" + Cur + @")")]
    private static partial Regex MoneyRe();

    [GeneratedRegex(@"(?<![a-z])(balance|bal|avl|avail|available)(?![a-z])|رصيد|الرصيد")]
    private static partial Regex BalanceWord();

    [GeneratedRegex(@"(?<![a-z])(debited|withdrawn|withdrawal|deducted|sent|transferred to|transfer to|paid to|outgoing|cash withdrawal)(?![a-z])" +
        @"|خصم|سحب|صادره|تحويل(?:(?!\.\s).){0,40}?الي|تم ارسال|ارسال مبلغ|حواله صادره|حولت")]
    private static partial Regex StrongDebit();

    [GeneratedRegex(@"(?<![a-z])(credited|deposited|deposit|received|refund|refunded|reversal|reversed|incoming|salary|transfer from(?! your))(?![a-z])" +
        @"|ايداع|اضافه|استلام|استلمت|استرداد|مسترد|وارده|راتب|تحويل (?:وارد )?من(?! ?حساب)")]
    private static partial Regex StrongCredit();

    [GeneratedRegex(@"(?<![a-z])(purchase|purchased|pos|spent|payment|paid|charged|atm|bill payment|used)(?![a-z])|شراء|مشتريات|دفع|نقاط البيع|الصراف")]
    private static partial Regex WeakDebit();

    [GeneratedRegex(@"(?:card|بطاقه|بطاقتك|بطاقتكم)[^\d\n]{0,30}?(?:[*x]+\s?)?(?<d>\d{4})(?!\d)|(?:[*x]{2,})\s?(?<d>\d{4})(?!\d)")]
    private static partial Regex CardRe();

    // merchant introducers; the merchant runs until a stop word, punctuation, a number/date or the end
    [GeneratedRegex(@"(?:(?<![a-z])(?:at|from|to|merchant:?|@)|(?<!\p{L})(?:لدي|عند|من|الي|التاجر:?|لصالح))\s+(?=(?<m>[a-z\p{IsArabic}][^,;\n]*))")]
    private static partial Regex MerchantRe();

    [GeneratedRegex(@"\s+(?:on|card|with|using|via|ref|reference|balance|bal|avl|available|date|in|for|is|has|was|your|txn|trx|to|credited|debited|using|successful|successfully|done|completed)(?![a-z])" +
        @"|\s+(?:بتاريخ|تاريخ|بطاقه|بطاقتك|رصيد|الرصيد|رصيدك|في|عبر|يوم|بمبلغ|مبلغ|بقيمه|الساعه|رقم|المرجع|باستخدام|الي|بنجاح)(?!\p{L})" +
        @"|[,;:!]|\.(?:\s|$)|\s+\d|\s*\(")]
    private static partial Regex MerchantStop();

    [GeneratedRegex(@"^(?:your|you|the|acc|account|a/c|card|ending|wallet|mobile|atm|pos|حساب|حسابك|بطاقه|بطاقتك|محفظه|محفظتك|الصراف)(?![a-z\p{IsArabic}])")]
    private static partial Regex NotMerchant();

    [GeneratedRegex(@"(?<!\d)(?<y>\d{4})-(?<mo>\d{1,2})-(?<d>\d{1,2})(?!\d)|(?<!\d)(?<d>\d{1,2})[/-](?<mo>\d{1,2})(?:[/-](?<y>\d{2,4}))?(?![\d/])" +
        @"|(?<!\d)(?<d>\d{1,2})[- ]?(?<mn>jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*[- ]?(?<y>\d{2,4})?(?!\d)")]
    private static partial Regex DateRe();

    [GeneratedRegex(@"(?<!\d)(?<h>\d{1,2}):(?<mi>\d{2})(?::\d{2})?(?!\d)\s*(?<ap>am|pm|ص|م(?!\p{L}))?")]
    private static partial Regex TimeRe();

    [GeneratedRegex(@"(?:\bref(?:erence)?(?:\s*(?:no|number|num|id))?|\b(?:txn|trx|transaction|trans)\s*(?:no|number|id|ref)|(?<![\p{L}])(?:رقم\s*(?:ال)?(?:مرجع|عمليه|حركه)|(?:ال)?مرجع))\.?\s*[:#.]?\s*(?<r>(?=[a-z0-9-]*\d)[a-z0-9][a-z0-9-]{3,29})(?![a-z0-9])")]
    private static partial Regex RefRe();

    private static readonly string[] Months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };

    // ---------------------------------------------------------------- public API
    /// <summary>SHA-256 (lowercase hex) of NormalizeSender(sender) | body | receivedAt (UTC ISO stamp).</summary>
    public static string Fingerprint(string? sender, string body, DateTimeOffset receivedAt)
    {
        var s = WafraService.NormalizeSender(sender) + "|" + (body ?? "") + "|" + IsoDate.Stamp(receivedAt);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    }

    /// <summary>True for OTP / verification / password / marketing texts.</summary>
    public static bool IsIgnorable(string body) => IgnoreRe().IsMatch(Fold(NormalizeText(body)));

    /// <summary>SHA-256 (lowercase hex) of NormalizeSender(sender) | NormalizeText(body), no time component: used for non-receiver
    /// origins without a bank reference, so the same shared/pasted/link text twice is a duplicate (W16).</summary>
    public static string ContentFingerprint(string? sender, string body)
    {
        var s = WafraService.NormalizeSender(sender) + "|" + NormalizeText(body);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    }

    /// <summary>W35: SHA-256 (lowercase hex) of NormalizeSender(sender) | ref:REFERENCE | amount | currency — the identity of a bank
    /// transaction whose SMS carries a reference number (non-receiver origins), independent of the exact wording.</summary>
    public static string ReferenceFingerprint(string? sender, string reference, decimal amount, string currency)
    {
        var s = WafraService.NormalizeSender(sender) + "|ref:" + reference.ToUpperInvariant() + "|" +
            amount.ToString("0.###", CultureInfo.InvariantCulture) + "|" + currency.ToUpperInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    }

    /// <summary>W35: the n-th "separate payment" fingerprint derived from a base one (n ≥ 2): SHA-256 of base#n.</summary>
    public static string SeparateFingerprint(string baseFingerprint, int n) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(baseFingerprint + "#" + n.ToString(CultureInfo.InvariantCulture))));

    /// <summary>The bank reference / transaction number in a bank SMS (uppercase), or null. Must contain a digit, 4–30 chars.</summary>
    public static string? Reference(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var m = RefRe().Match(Fold(NormalizeText(body)));
        return m.Success ? m.Groups["r"].Value.ToUpperInvariant() : null;
    }

    /// <summary>
    /// Parses a bank SMS, or null when it is not a clear money movement (never guesses). receivedAt is an absolute instant; it is
    /// converted to <paramref name="zone"/> (default TimeZoneInfo.Local) before any date is inferred (W25). Fingerprint: Receiver
    /// → sender|body|receivedAt (UTC); other origins → ReferenceFingerprint when the SMS has a bank reference, else
    /// ContentFingerprint (no time).
    /// </summary>
    public static ParsedSms? Parse(string? sender, string? body, DateTimeOffset receivedAt, TimeZoneInfo? zone = null,
        CaptureOrigin origin = CaptureOrigin.Receiver)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var text = NormalizeText(body);
        var folded = Fold(text);
        if (IgnoreRe().IsMatch(folded)) return null;

        // amount (+ balance): the first money figure not introduced by a balance word is the transaction amount
        decimal? amount = null, balance = null; string? currency = null;
        var prevEnd = 0;
        foreach (Match m in MoneyRe().Matches(folded))
        {
            var lead = folded[prevEnd..m.Index];
            if (lead.Length > 28) lead = lead[^28..];
            prevEnd = m.Index + m.Length;
            var isBalance = BalanceWord().IsMatch(lead);
            var numText = (m.Groups["n1"].Success ? m.Groups["n1"].Value : m.Groups["n2"].Value).Replace(",", "");
            if (!decimal.TryParse(numText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) continue;
            var cur = CurrencyOf(m.Groups["c1"].Success ? m.Groups["c1"].Value : m.Groups["c2"].Value);
            if (isBalance) { if (amount is not null && balance is null && cur == currency) balance = value; continue; }
            if (amount is null) { amount = value; currency = cur; }
        }
        if (amount is not decimal amt || currency is null || amt <= 0 || amt > Money.MaxAmount) return null;

        // direction
        var dirText = MaskCardTypes(folded);
        var sd = StrongDebit().IsMatch(dirText); var sc = StrongCredit().IsMatch(dirText);
        CaptureDirection dir;
        if (sd && !sc) dir = CaptureDirection.Debit;
        else if (sc && !sd) dir = CaptureDirection.Credit;
        else if (!sd && !sc && WeakDebit().IsMatch(dirText)) dir = CaptureDirection.Debit;
        else return null;

        var card = CardRe().Match(folded);
        var rm = RefRe().Match(folded);
        var reference = rm.Success ? rm.Groups["r"].Value.ToUpperInvariant() : null;
        var fp = origin == CaptureOrigin.Receiver ? Fingerprint(sender, body, receivedAt)
            : reference is not null ? ReferenceFingerprint(sender, reference, amt, currency) : ContentFingerprint(sender, body);
        return new ParsedSms(amt, currency, dir, Merchant(text, folded, dir), card.Success ? card.Groups["d"].Value : null,
            balance, OccurredAt(folded, receivedAt, zone ?? TimeZoneInfo.Local), fp) { Reference = reference };
    }

    private static string CurrencyOf(string c) =>
        c.Contains("usd") || c.Contains('$') || c.StartsWith("دولار", StringComparison.Ordinal) ? "USD" : "JOD";

    private static string? Merchant(string text, string folded, CaptureDirection dir)
    {
        foreach (Match m in MerchantRe().Matches(folded))
        {
            var intro = folded.Substring(m.Index, m.Groups["m"].Index - m.Index).Trim();
            // "from X" names a payer (credit); "to X" a payee (debit)
            if (intro is "from" or "من" && dir == CaptureDirection.Debit) continue;
            if (intro is "to" or "الي" or "لصالح" && dir == CaptureDirection.Credit) continue;
            var g = m.Groups["m"];
            var tail = folded.Substring(g.Index, g.Length);
            if (NotMerchant().IsMatch(tail)) continue;
            var stop = MerchantStop().Match(tail);
            var len = stop.Success ? stop.Index : tail.Length;
            var name = text.Substring(g.Index, len).Trim().TrimEnd('-', '/', '*', '.');
            if (name.Length < 2 || MoneyRe().IsMatch(Fold(name))) continue;
            return name.Length > 40 ? name[..40].Trim() : name;
        }
        return null;
    }

    private static DateTimeOffset OccurredAt(string folded, DateTimeOffset receivedInstant, TimeZoneInfo zone)
    {
        var received = TimeZoneInfo.ConvertTime(receivedInstant, zone);
        var local = received.DateTime;
        DateOnly? date = null;
        var dm = DateRe().Match(folded);
        if (dm.Success)
        {
            var d = int.Parse(dm.Groups["d"].Value, CultureInfo.InvariantCulture);
            var mo = dm.Groups["mn"].Success ? Array.IndexOf(Months, dm.Groups["mn"].Value) + 1
                : int.Parse(dm.Groups["mo"].Value, CultureInfo.InvariantCulture);
            var y = local.Year;
            if (dm.Groups["y"].Success)
            {
                y = int.Parse(dm.Groups["y"].Value, CultureInfo.InvariantCulture);
                if (y < 100) y += 2000;
            }
            if (mo is >= 1 and <= 12 && y is >= 2000 and <= 2100 && d >= 1 && d <= DateTime.DaysInMonth(y, mo))
            {
                var cand = new DateOnly(y, mo, d);
                if (!dm.Groups["y"].Success && cand.ToDateTime(TimeOnly.MinValue) > local.AddDays(1)) cand = cand.AddYears(-1);
                date = cand;
            }
        }
        TimeOnly? time = null;
        var tm = TimeRe().Match(folded);
        if (tm.Success)
        {
            var h = int.Parse(tm.Groups["h"].Value, CultureInfo.InvariantCulture); var mi = int.Parse(tm.Groups["mi"].Value, CultureInfo.InvariantCulture);
            var ap = tm.Groups["ap"].Value;
            if (ap is "pm" or "م" && h is >= 1 and < 12) h += 12;
            if (ap is "am" or "ص" && h == 12) h = 0;
            if (h is >= 0 and <= 23 && mi is >= 0 and <= 59) time = new TimeOnly(h, mi);
        }
        var day = date ?? DateOnly.FromDateTime(local);
        var at = day.ToDateTime(time ?? (day == DateOnly.FromDateTime(local) ? TimeOnly.FromDateTime(local) : new TimeOnly(12, 0)));
        // implausible (more than 45 days old or in the future) → the receive time
        if (at < local.AddDays(-45) || at > local.AddHours(1)) return received;
        return new DateTimeOffset(at, zone.IsInvalidTime(at) ? received.Offset : zone.GetUtcOffset(at));
    }

    /// <summary>
    /// Merchant key for rules: uppercase, branch suffixes cut (" - …", " فرع …", "#12"), digits and punctuation removed,
    /// spaces collapsed, trailing city/country/company tokens dropped (AMMAN, JO, JORDAN, LLC, عمان, …).
    /// </summary>
    public static string NormalizeMerchant(string? merchant)
    {
        var s = NormalizeText(merchant).ToUpperInvariant();
        foreach (var cut in new[] { " - ", " – ", " / ", " فرع ", " BRANCH ", " BR " })
        {
            var i = s.IndexOf(cut, StringComparison.Ordinal);
            if (i > 0) s = s[..i];
        }
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) sb.Append(char.IsLetter(ch) || ch == '&' ? ch : ' ');
        var words = Spaces().Replace(sb.ToString(), " ").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        string[] noise = { "JO", "JOR", "JORDAN", "AMMAN", "AMM", "IRBID", "ZARQA", "AQABA", "BR", "BRANCH", "LLC", "CO", "LTD", "JOD",
            "عمان", "الاردن", "الأردن", "اربد", "إربد", "الزرقاء", "العقبة", "فرع" };
        while (words.Count > 1 && noise.Contains(words[^1])) words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }
}
