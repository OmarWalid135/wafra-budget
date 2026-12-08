using System.Globalization;

namespace Wafra.Core;

/// <summary>Calendar-date helpers ('yyyy-MM-dd', no time zones).</summary>
public static class IsoDate
{
    public const string Format = "yyyy-MM-dd";

    public static string ToIso(this DateOnly d) => d.ToString(Format, CultureInfo.InvariantCulture);

    public static bool TryParse(string? s, out DateOnly d) =>
        DateOnly.TryParseExact(s, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && s!.Length == 10;

    /// <summary>Parses 'yyyy-MM-dd' or throws err_date.</summary>
    public static DateOnly Parse(string? s) => TryParse(s, out var d) ? d : throw new DomainException(ErrorCodes.Date);

    public static bool IsIsoDate(string? s) => TryParse(s, out _);

    /// <summary>b − a in days.</summary>
    public static int DaysBetween(DateOnly a, DateOnly b) => b.DayNumber - a.DayNumber;

    /// <summary>0 = Sunday … 6 = Saturday.</summary>
    public static int DayOfWeek(DateOnly d) => (int)d.DayOfWeek;

    /// <summary>Calendar months with end-of-month clamping (Jan 31 + 1 → Feb 28/29).</summary>
    public static DateOnly AddMonthsClamped(DateOnly d, int n) => d.AddMonths(n);

    public static (DateOnly From, DateOnly To) MonthRange(DateOnly d) =>
        (new DateOnly(d.Year, d.Month, 1), new DateOnly(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month)));

    /// <summary>Local calendar date of an ISO timestamp (JS todayISO(stamp)); null if unparsable.</summary>
    public static DateOnly? LocalDateOfStamp(string? stamp)
    {
        if (string.IsNullOrEmpty(stamp)) return null;
        if (!DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)) return null;
        return DateOnly.FromDateTime(dto.ToLocalTime().DateTime);
    }

    /// <summary>JS toISOString format: yyyy-MM-ddTHH:mm:ss.fffZ.</summary>
    public static string Stamp(DateTimeOffset t) =>
        t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>Stamp of local noon of a date (JS localNoonStamp).</summary>
    public static string LocalNoonStamp(DateOnly d)
    {
        var local = d.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Local);
        return Stamp(new DateTimeOffset(local));
    }
}
