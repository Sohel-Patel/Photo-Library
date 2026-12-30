using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Small pieces of check 3.4 that need no phone, so they can be tested alone: how the texts of the app are read, which
/// console lines are allowed while the server is off, and how the made-up pictures get their colours.
/// </summary>
public static partial class OnlineStatusRules
{
    /// <summary>
    /// The one console line that is normal while the server is off: a picture that the app's file proxy cannot get is
    /// answered with 502, and the WebView writes "Failed to load resource: the server responded with a status of 502".
    /// Nothing else is allowed, and not while the server is on.
    /// </summary>
    public static bool IsExpectedWhileOff(string consoleText) =>
        consoleText.Contains("status of 502", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "Server is off · last seen 4:03 pm" (the phone's own short time: 12 or 24 hours, today). Older times ("yesterday 18:42",
    /// "5 Dec 18:42") are not this shape.
    /// </summary>
    public static bool IsOffTextWithTimeToday(string text) => OffTodayRegex().IsMatch(Normalize(text));

    /// <summary>The time of day in a text such as "Server is off · last seen 4:03 pm" or "Last seen 18:42", or null.</summary>
    public static TimeSpan? ClockIn(string text)
    {
        var match = ClockRegex().Match(Normalize(text));
        if (!match.Success)
        {
            return null;
        }

        var hour = int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
        var ampm = match.Groups["ap"].Value.ToLowerInvariant();
        if (ampm == "pm" && hour < 12)
        {
            hour += 12;
        }
        else if (ampm == "am" && hour == 12)
        {
            hour = 0;
        }

        return hour > 23 || minute > 59 ? null : new TimeSpan(hour, minute, 0);
    }

    /// <summary>True when the clock time in <paramref name="text"/> is within <paramref name="minutes"/> minutes of <paramref name="now"/> (round midnight too).</summary>
    public static bool ClockIsNear(string text, DateTime now, int minutes)
    {
        var clock = ClockIn(text);
        if (clock is null)
        {
            return false;
        }

        var difference = Math.Abs((now.TimeOfDay - clock.Value).TotalMinutes);
        return Math.Min(difference, 24 * 60 - difference) <= minutes;
    }

    /// <summary>"2.5 GB used" → 2.5, "512 MB used" → 0.5 (the "Your storage" line of a person without a limit, task 5.5), or null for another text.</summary>
    public static double? ReadUsedGb(string text)
    {
        var match = UsedRegex().Match(text.Trim());
        if (!match.Success)
        {
            return null;
        }

        var used = double.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture);
        return match.Groups["u"].Value == "GB" ? used : used / 1024;
    }

    /// <summary>"Largest file: 4,096 MB" → 4096, or null when the text has another shape.</summary>
    public static long? ReadLargestFileMb(string text)
    {
        var match = LargestRegex().Match(text.Trim());
        return match.Success ? long.Parse(match.Groups["max"].Value.Replace(",", "", StringComparison.Ordinal), CultureInfo.InvariantCulture) : null;
    }

    /// <summary>How many lines of a server's log are a request for <c>server/info</c> (the "who are you?" question).</summary>
    public static int CountInfoRequests(IEnumerable<string> logLines) =>
        logLines.Count(line => line.Contains("GET /api/v1/server/info", StringComparison.Ordinal));

    /// <summary>A colour for picture number <paramref name="index"/>; no two indexes below 65,536 give the same colour, so no two pictures are the same file.</summary>
    public static (byte R, byte G, byte B) PictureColor(int index) =>
        ((byte)(index & 0xFF), (byte)((index >> 8) & 0xFF), (byte)(60 + (index * 37) % 150));

    // The phone writes a narrow no-break space before "pm" in newer Android versions.
    private static string Normalize(string text) => text.Replace(' ', ' ').Replace(' ', ' ').Trim();

    [GeneratedRegex(@"^Server is off · last seen \d{1,2}:\d{2}( ?[AaPp][Mm])?$")]
    private static partial Regex OffTodayRegex();

    [GeneratedRegex(@"(?<h>\d{1,2}):(?<m>\d{2})(?: ?(?<ap>[AaPp][Mm]))?")]
    private static partial Regex ClockRegex();

    [GeneratedRegex(@"^(?<n>[\d.,]+) (?<u>GB|MB) used$")]
    private static partial Regex UsedRegex();

    [GeneratedRegex(@"^Largest file: (?<max>[\d,]+) MB$")]
    private static partial Regex LargestRegex();
}
