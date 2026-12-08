using Wafra.Core;

namespace Wafra.UI.Services;

/// <summary>Multi income sources (Recurring income rules): names, per-occurrence expectations, "did you receive?" snoozes.</summary>
public sealed partial class AppState
{
    /// <summary>Income type chips (wizard + Income sources page) → category ids.</summary>
    public static readonly IReadOnlyList<(string Key, string CatId)> IncomeTypes =
    [
        ("salary", "cat_salary"), ("freelance", "cat_freelance"), ("rental", "cat_rental"), ("business", "cat_business"),
        ("allowance", "cat_allowance"), ("side", "cat_side"), ("other", "cat_other_income"),
    ];

    public string IncomeSourceName(Recurring r) => string.IsNullOrWhiteSpace(r.Note) ? CatName(r.CatId) : r.Note!;

    /// <summary>Expected amount of one occurrence: Amount for fixed sources; for variable sources (Amount = expected per
    /// month) the monthly amount divided by the occurrences in that month.</summary>
    public decimal ExpectedPerOccurrence(Recurring r, DateOnly occurrence)
    {
        if (!r.Variable || r.Freq == RecurrenceFreq.Monthly) return r.Amount;
        var (from, to) = (new DateOnly(occurrence.Year, occurrence.Month, 1), new DateOnly(occurrence.Year, occurrence.Month, DaysInMonth(occurrence)));
        var n = Math.Max(1, WafraService.Occurrences(r, from, to).Count());
        return Math.Round(r.Amount / n, _loc.Decimals, MidpointRounding.ToZero);
    }

    /// <summary>The start date when a source has not started yet (StartsOn after today, nothing received): show
    /// "starts 1 Jan" instead of "0 / 650".</summary>
    public DateOnly? NotStartedYet(IncomeSourceRow row) =>
        row.StartsOn is DateOnly so && so > Today && row.Received == 0 ? so : null;

    private readonly HashSet<string> _incomeSnoozed = new();

    /// <summary>"Not yet": hides the check-in for this occurrence until the app restarts (the reminder still fires).</summary>
    public void SnoozeIncomeCheck(string recurringId, DateOnly occurrence)
    {
        _incomeSnoozed.Add(recurringId + "|" + occurrence.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        NotifyChanged();
    }

    public bool IncomeCheckSnoozed(string recurringId, DateOnly occurrence) =>
        _incomeSnoozed.Contains(recurringId + "|" + occurrence.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
}
