using System.Globalization;

namespace PhotoLibrary.Core.Assets;

/// <summary>
/// One month of the timeline, written as <c>yyyy-MM</c> (for example <c>2026-12</c>).
/// It is a local month: it is compared with the clock time where the photo was taken.
/// </summary>
public readonly record struct TimelineMonth
{
    public TimelineMonth(int year, int month)
    {
        // Year 9999 is left out: its December would end in year 10000, which DateTime cannot hold.
        ArgumentOutOfRangeException.ThrowIfLessThan(year, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(year, 9998);
        ArgumentOutOfRangeException.ThrowIfLessThan(month, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(month, 12);

        Year = year;
        Month = month;
    }

    public int Year { get; }
    public int Month { get; }

    /// <summary>The first moment of the month, for example 1 December 2026 00:00.</summary>
    public DateTime Start => new(Year, Month, 1);

    /// <summary>The first moment of the NEXT month. A photo is in this month if Start &lt;= time &lt; End.</summary>
    public DateTime End => Start.AddMonths(1);

    /// <summary>
    /// Reads text like "2026-12". Only this exact form is accepted: 4 digits, a dash, 2 digits, and a month from 01 to 12.
    /// </summary>
    public static bool TryParse(string? text, out TimelineMonth month)
    {
        month = default;
        if (text is not { Length: 7 } || text[4] != '-'
            || !int.TryParse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            || !int.TryParse(text.AsSpan(5, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var monthNumber)
            || year is < 1 or > 9998
            || monthNumber is < 1 or > 12)
        {
            return false;
        }

        month = new TimelineMonth(year, monthNumber);
        return true;
    }

    /// <summary>For example "2026-03".</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Year:D4}-{Month:D2}");
}
