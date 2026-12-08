using System.Globalization;
using System.Text.RegularExpressions;

namespace Wafra.Core;

/// <summary>Currency rounding and minor units. JOD/KWD/BHD/OMR = 3 decimals, else 2. Half away from zero.</summary>
public static partial class Money
{
    public const decimal MaxAmount = 1_000_000_000m;
    public static readonly IReadOnlyList<string> Currencies = new[] { "JOD", "USD", "EGP", "SAR", "AED" };

    public static int Decimals(string? currency) =>
        (currency ?? "JOD").ToUpperInvariant() is "JOD" or "KWD" or "BHD" or "OMR" ? 3 : 2;

    private static decimal Scale(string? cur) => Decimals(cur) == 3 ? 1000m : 100m;

    public static long ToMinor(decimal amount, string? currency) =>
        (long)Math.Round(amount * Scale(currency), 0, MidpointRounding.AwayFromZero);

    public static decimal FromMinor(long minor, string? currency) => Normalize(minor / Scale(currency));

    public static decimal Round(decimal amount, string? currency) =>
        Normalize(Math.Round(amount, Decimals(currency), MidpointRounding.AwayFromZero));

    public static decimal Sum(IEnumerable<decimal> amounts, string? currency) =>
        FromMinor(amounts.Sum(a => ToMinor(a, currency)), currency);

    /// <summary>Removes trailing zeros (2.500 → 2.5) so values look like the JS numbers.</summary>
    public static decimal Normalize(decimal d) => d / 1.0000000000000000000000000000m;

    /// <summary>Fixed decimals for display/CSV (JS toFixed).</summary>
    public static string Format(decimal amount, string? currency) =>
        amount.ToString("F" + Decimals(currency), CultureInfo.InvariantCulture);

    // ------------------------------------------------------------ parsing
    /// <summary>Arabic-Indic/Persian digits → Latin, ٫ → '.', ٬ → ',', strips whitespace, NBSP, LRM/RLM/ALM.</summary>
    public static string NormalizeDigits(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c >= '٠' && c <= '٩') sb.Append((char)('0' + (c - '٠')));
            else if (c >= '۰' && c <= '۹') sb.Append((char)('0' + (c - '۰')));
            else if (c == '٫') sb.Append('.');
            else if (c == '٬') sb.Append(',');
            else if (char.IsWhiteSpace(c) || c is '\u00A0' or '\u202F' or '\u200E' or '\u200F' or '\u061C' or '\uFEFF') { }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"^(?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]+)(?:\.[0-9]*)?$|^\.[0-9]+$")]
    internal static partial Regex NumRe();

    /// <summary>
    /// Strict amount parser (JS parseAmount): Latin/Arabic-Indic/Persian digits, '.' or '٫' decimal,
    /// ',' or '٬' thousands (groups of 3 only). Excess significant decimals → err_amount. Result ≥ 0, ≤ 1e9, rounded.
    /// </summary>
    public static decimal ParseAmount(string? input, string? currency = "JOD")
    {
        if (input is null) throw new DomainException(ErrorCodes.Amount);
        var s = NormalizeDigits(input);
        if (!NumRe().IsMatch(s)) throw new DomainException(ErrorCodes.Amount);
        s = s.Replace(",", "");
        var dot = s.IndexOf('.');
        if (dot >= 0 && s[(dot + 1)..].TrimEnd('0').Length > Decimals(currency)) throw new DomainException(ErrorCodes.Amount);
        if (s.EndsWith('.')) s += "0";
        if (s.StartsWith('.')) s = "0" + s;
        if (!decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n))
            throw new DomainException(ErrorCodes.Amount);
        return ParseAmount(n, currency);
    }

    /// <summary>Numeric amount: must be 0 ≤ n ≤ 1e9; rounded to the currency.</summary>
    public static decimal ParseAmount(decimal n, string? currency = "JOD")
    {
        if (n < 0 || n > MaxAmount) throw new DomainException(ErrorCodes.Amount);
        return Round(n, currency);
    }

    /// <summary>Signed amount (leading '-' or '−' allowed).</summary>
    public static decimal ParseSigned(string input, string? currency = "JOD")
    {
        var s = input.Trim();
        if (s.StartsWith('-') || s.StartsWith('−')) return -ParseAmount(s[1..], currency);
        return ParseAmount(s, currency);
    }

    public static decimal ParseSigned(decimal n, string? currency = "JOD") =>
        n < 0 ? -ParseAmount(-n, currency) : ParseAmount(n, currency);
}
