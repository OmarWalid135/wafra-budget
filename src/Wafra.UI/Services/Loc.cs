using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Wafra.UI.Services;

/// <summary>
/// AR/EN strings (ported 1:1 from app/i18n.js, see LocStrings.g.cs) plus culture-independent money/date
/// formatting. Default language is Arabic. Formatting never depends on the host's ICU/culture data
/// (Blazor WASM may run with invariant globalization), so Arabic UI always shows Latin digits.
/// </summary>
public sealed partial class Loc
{
    private string _lang = "ar";
    private string _currency = "JOD";

    /// <summary>Raised after <see cref="Lang"/> or <see cref="Currency"/> changes.</summary>
    public event Action? Changed;

    /// <summary>"ar" (default) or "en".</summary>
    public string Lang
    {
        get => _lang;
        set
        {
            var v = value == "en" ? "en" : "ar";
            if (v == _lang) return;
            _lang = v;
            Changed?.Invoke();
        }
    }

    public string Currency
    {
        get => _currency;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? "JOD" : value.Trim().ToUpperInvariant();
            if (v == _currency) return;
            _currency = v;
            Changed?.Invoke();
        }
    }

    public bool IsRtl => _lang == "ar";
    public string Dir => IsRtl ? "rtl" : "ltr";

    /// <summary>Decimals for the current currency (3 for JOD/KWD/BHD/OMR, else 2).</summary>
    public int Decimals => DecimalsFor(_currency);
    public static int DecimalsFor(string? currency) =>
        (currency ?? "JOD").ToUpperInvariant() is "JOD" or "KWD" or "BHD" or "OMR" ? 3 : 2;

    // ------------------------------------------------------------------ strings
    /// <summary>Translated string; falls back to English, then to the key itself (visible).</summary>
    public string this[string key] => Raw(key);

    public bool Has(string key) =>
        LocStringsPrivacy.En.ContainsKey(key) || LocStringsExtra.En.ContainsKey(key) || LocStringsV4.En.ContainsKey(key) || LocStrings.Ar.ContainsKey(key) || LocStrings.En.ContainsKey(key);

    private string Raw(string key)
    {
        // hand-written supplement first (LocStrings.Extra.cs), then the strings generated from app/i18n.js; EN fallback
        var privacy = IsRtl ? LocStringsPrivacy.Ar : LocStringsPrivacy.En; // LocStrings.Privacy.cs (overrides privacy_note)
        if (privacy.TryGetValue(key, out var s)) return s;
        var extra = IsRtl ? LocStringsExtra.Ar : LocStringsExtra.En;
        if (extra.TryGetValue(key, out s)) return s;
        var v4 = IsRtl ? LocStringsV4.Ar : LocStringsV4.En;
        if (v4.TryGetValue(key, out s)) return s;
        var dict = IsRtl ? LocStrings.Ar : LocStrings.En;
        if (dict.TryGetValue(key, out s)) return s;
        if (LocStringsPrivacy.En.TryGetValue(key, out s)) return s;
        if (LocStringsExtra.En.TryGetValue(key, out s)) return s;
        if (LocStringsV4.En.TryGetValue(key, out s)) return s;
        if (LocStrings.En.TryGetValue(key, out s)) return s;
        return key;
    }

    /// <summary>t(key, vars): fills {placeholders}; unknown placeholders stay visible.</summary>
    public string T(string key, IReadOnlyDictionary<string, object?>? vars = null)
    {
        var s = Raw(key);
        if (vars is null || vars.Count == 0) return s;
        return PlaceholderRe().Replace(s, m =>
            vars.TryGetValue(m.Groups[1].Value, out var v) && v is not null ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : m.Value);
    }

    /// <summary>Convenience: T("key", ("x", value), ...).</summary>
    public string T(string key, params (string Name, object? Value)[] vars)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (n, v) in vars) d[n] = v;
        return T(key, d);
    }

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex PlaceholderRe();

    // ------------------------------------------------------------------ money
    private static readonly Dictionary<string, string> SymAr = new(StringComparer.Ordinal)
    {
        ["JOD"] = "د.أ", ["USD"] = "$", ["EGP"] = "ج.م", ["SAR"] = "ر.س", ["AED"] = "د.إ",
        ["KWD"] = "د.ك", ["BHD"] = "د.ب", ["OMR"] = "ر.ع",
    };

    /// <summary>Money with the currency (Latin digits, thousands separators). signed: +/− prefix except zero.</summary>
    public string Money(decimal n, bool signed = false)
    {
        var d = Decimals;
        var abs = Math.Abs(decimal.Round(n, d, MidpointRounding.AwayFromZero));
        var num = abs.ToString("N" + d, CultureInfo.InvariantCulture);
        var sign = abs == 0 ? "" : n < 0 ? "−" : signed ? "+" : "";
        if (IsRtl)
        {
            var sym = SymAr.TryGetValue(_currency, out var s) ? s : _currency;
            // the whole value is rendered inside an isolated LTR <bdi class="num">, so keep "sign number symbol"
            return sign + num + " " + sym;
        }
        return sign + _currency + " " + num;
    }

    public string Money(decimal? n, bool signed = false) => Money(n ?? 0m, signed);

    /// <summary>Money in an explicit currency (e.g. a USD bank SMS while the ledger is JOD).</summary>
    public string MoneyIn(decimal n, string? currency)
    {
        var c = string.IsNullOrWhiteSpace(currency) ? _currency : currency.Trim().ToUpperInvariant();
        if (c == _currency) return Money(n);
        var saved = _currency;
        _currency = c; // formatting only; no Changed event
        try { return Money(n); }
        finally { _currency = saved; }
    }

    /// <summary>Plain number for inputs/keypad: "12.5" (no grouping, trailing zeros trimmed).</summary>
    public string PlainNum(decimal n)
    {
        var s = decimal.Round(n, Decimals, MidpointRounding.AwayFromZero).ToString("F" + Decimals, CultureInfo.InvariantCulture);
        if (s.Contains('.')) s = s.TrimEnd('0').TrimEnd('.');
        return s;
    }

    public string Placeholder0 => 0m.ToString("F" + Decimals, CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ dates (ISO 'YYYY-MM-DD', culture-free)
    private static readonly string[] MonthsEn = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
    private static readonly string[] MonthsEnShort = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    // Levantine month names (as used in Jordan)
    private static readonly string[] MonthsAr = ["كانون الثاني", "شباط", "آذار", "نيسان", "أيار", "حزيران", "تموز", "آب", "أيلول", "تشرين الأول", "تشرين الثاني", "كانون الأول"];
    private static readonly string[] DaysEn = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
    private static readonly string[] DaysAr = ["الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];

    public static bool TryParseIso(string? iso, out DateOnly date) =>
        DateOnly.TryParseExact(iso ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>"8 Dec" / "8 كانون الأول".</summary>
    public string DateShort(string? iso)
    {
        if (!TryParseIso(iso, out var d)) return iso ?? "";
        return IsRtl ? $"{d.Day} {MonthsAr[d.Month - 1]}" : $"{d.Day} {MonthsEnShort[d.Month - 1]}";
    }

    /// <summary>"8 Dec 2026" / "8 كانون الأول 2026".</summary>
    public string DateLong(string? iso)
    {
        if (!TryParseIso(iso, out var d)) return iso ?? "";
        return DateShort(iso) + " " + d.Year.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>"December 2026" / "كانون الأول 2026".</summary>
    public string MonthTitle(string? iso)
    {
        if (!TryParseIso(iso, out var d)) return iso ?? "";
        return (IsRtl ? MonthsAr[d.Month - 1] : MonthsEn[d.Month - 1]) + " " + d.Year.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>0 = Sunday.</summary>
    public string WeekdayName(int dow) => (IsRtl ? DaysAr : DaysEn)[((dow % 7) + 7) % 7];

    /// <summary>"Today" / "Yesterday" / "Monday, 7 December".</summary>
    public string DayLabel(string iso, string todayIso)
    {
        if (iso == todayIso) return this["today"];
        if (TryParseIso(todayIso, out var t) && Iso(t.AddDays(-1)) == iso) return this["yesterday"];
        if (!TryParseIso(iso, out var d)) return iso;
        var wd = WeekdayName((int)d.DayOfWeek);
        return IsRtl ? $"{wd}، {d.Day} {MonthsAr[d.Month - 1]}" : $"{wd}, {d.Day} {MonthsEn[d.Month - 1]}";
    }

    public string DateShort(DateOnly d) => DateShort(Iso(d));
    public string DateShort(DateOnly? d) => d is null ? "" : DateShort(Iso(d.Value));
    public string DateLong(DateOnly d) => DateLong(Iso(d));
    public string DateLong(DateOnly? d) => d is null ? "" : DateLong(Iso(d.Value));
    public string MonthTitle(DateOnly d) => MonthTitle(Iso(d));
    public string DayLabel(DateOnly d, DateOnly today) => DayLabel(Iso(d), Iso(today));

    private static readonly string[] DaysEnShort = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    private static readonly string[] DaysArShort = ["أحد", "اثنين", "ثلاثاء", "أربعاء", "خميس", "جمعة", "سبت"];

    /// <summary>"Sun" / "أحد".</summary>
    public string WeekdayShort(DayOfWeek d) => (IsRtl ? DaysArShort : DaysEnShort)[(int)d];

    /// <summary>Week order for day chips: Arabic (Jordan) starts on Saturday, English on Sunday.</summary>
    public IReadOnlyList<DayOfWeek> WeekOrder => IsRtl
        ? [DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday]
        : [DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday];

    /// <summary>"21:00" (24 h, Latin digits, both languages).</summary>
    public static string TimeText(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static bool TryParseTime(string? s, out TimeOnly t) =>
        TimeOnly.TryParseExact(NormalizeDigits(s ?? "").Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out t);

    /// <summary>Joins a list with the language's comma.</summary>
    public string JoinList(IEnumerable<string> items) => string.Join(IsRtl ? "، " : ", ", items);

    /// <summary>Arabic-Indic / Persian digits → Latin (for simple integer fields).</summary>
    public static string NormalizeDigits(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch >= '٠' && ch <= '٩') sb.Append((char)('0' + ch - '٠'));
            else if (ch >= '۰' && ch <= '۹') sb.Append((char)('0' + ch - '۰'));
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>"Monthly on day 25" / "Every Thursday" / "Every other Thursday".</summary>
    public string Schedule(Wafra.Core.RecurrenceFreq f, int day) => f switch
    {
        Wafra.Core.RecurrenceFreq.Weekly => T("weekly_on", ("d", WeekdayName(day))),
        Wafra.Core.RecurrenceFreq.Biweekly => T("biweekly_on", ("d", WeekdayName(day))),
        _ => T("monthly_on", ("d", day)),
    };
}
