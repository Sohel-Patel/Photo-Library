using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>One request line of the server's log: "HTTP POST /api/v1/uploads responded 201 in 12.3 ms".</summary>
public sealed record LoggedRequest(string Method, string Path, int Status);

/// <summary>One "Uploading 1/1 name 123/456 sent=789" line of the engine page's own log.</summary>
public sealed record PageLogLine(string Time, string Stage, string FileName, long BytesDone, long BytesTotal, long Sent);

/// <summary>
/// The pure parts of check 3.7 (tested without a phone): reading numbers from the phone's text answers (CPU time, battery
/// temperature, free space), reading the server's request log, and reading the engine page's log.
/// </summary>
public static partial class BackupCheckRules
{
    /// <summary>
    /// CPU seconds (user + system) of a process, from <c>/proc/&lt;pid&gt;/stat</c>. The name of the process is in brackets and may hold
    /// spaces, so the fields are counted from the LAST closing bracket. Null when the text is not a stat line.
    /// </summary>
    public static double? CpuSeconds(string procStat, int ticksPerSecond = 100)
    {
        var close = procStat.LastIndexOf(')');
        if (close < 0 || ticksPerSecond <= 0)
        {
            return null;
        }

        var fields = procStat[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // After the name: state (field 3) is fields[0], so utime (field 14) is fields[11] and stime (field 15) is fields[12].
        if (fields.Length < 13
            || !long.TryParse(fields[11], NumberStyles.None, CultureInfo.InvariantCulture, out var user)
            || !long.TryParse(fields[12], NumberStyles.None, CultureInfo.InvariantCulture, out var system))
        {
            return null;
        }

        return (user + system) / (double)ticksPerSecond;
    }

    /// <summary>The battery temperature in degrees, from <c>dumpsys battery</c> ("temperature: 285" is 28.5). Null when it is not there.</summary>
    public static double? BatteryTemperature(string dumpsysBattery)
    {
        var match = TemperatureRegex().Match(dumpsysBattery);
        return match.Success ? int.Parse(match.Groups["t"].Value, CultureInfo.InvariantCulture) / 10.0 : null;
    }

    /// <summary>Free kilobytes from <c>df /data</c> (the "Available" column of the last line). Null when it cannot be read.</summary>
    public static long? FreeKilobytes(string dfOutput)
    {
        var line = dfOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => char.IsLetter(l.FirstOrDefault()) || l.StartsWith('/'));
        if (line is null)
        {
            return null;
        }

        var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return columns.Length >= 4 && long.TryParse(columns[3], NumberStyles.None, CultureInfo.InvariantCulture, out var free) ? free : null;
    }

    /// <summary>The requests in the server's log (the lines Serilog writes for every request), in order.</summary>
    public static IReadOnlyList<LoggedRequest> Requests(IEnumerable<string> logLines)
    {
        var list = new List<LoggedRequest>();
        foreach (var line in logLines)
        {
            var match = RequestRegex().Match(line);
            if (match.Success)
            {
                list.Add(new LoggedRequest(match.Groups["m"].Value, match.Groups["p"].Value, int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture)));
            }
        }

        return list;
    }

    /// <summary>How many requests with this method and a path that starts with <paramref name="pathStart"/> (a query part is ignored).</summary>
    public static int Count(IEnumerable<LoggedRequest> requests, string method, string pathStart) =>
        requests.Count(r => r.Method == method && r.Path.StartsWith(pathStart, StringComparison.Ordinal));

    /// <summary>The lines of the engine page's log (<c>HH:mm:ss Uploading 1/1 name 123/456 sent=789</c>), the ones that say a stage.</summary>
    public static IReadOnlyList<PageLogLine> PageLog(IEnumerable<string> lines)
    {
        var list = new List<PageLogLine>();
        foreach (var line in lines)
        {
            var match = PageLogRegex().Match(line);
            if (match.Success)
            {
                list.Add(new PageLogLine(
                    match.Groups["t"].Value, match.Groups["stage"].Value, match.Groups["name"].Value,
                    long.Parse(match.Groups["done"].Value, CultureInfo.InvariantCulture), long.Parse(match.Groups["total"].Value, CultureInfo.InvariantCulture),
                    long.Parse(match.Groups["sent"].Value, CultureInfo.InvariantCulture)));
            }
        }

        return list;
    }

    /// <summary>
    /// "Did it go on from where it stopped?": the first Uploading line AFTER the last line of <paramref name="breakStage"/> (for example
    /// WaitingForServer). Its bytes-done is the offset the engine went on from; 0 means it started again from the beginning. Null when
    /// there is no such line.
    /// </summary>
    public static PageLogLine? FirstUploadingAfter(IReadOnlyList<PageLogLine> log, string breakStage)
    {
        var last = -1;
        for (var i = 0; i < log.Count; i++)
        {
            if (log[i].Stage == breakStage)
            {
                last = i;
            }
        }

        return last < 0 ? null : log.Skip(last + 1).FirstOrDefault(l => l.Stage == "Uploading");
    }

    /// <summary>The first Uploading line of a log (after an app restart the log starts empty).</summary>
    public static PageLogLine? FirstUploading(IReadOnlyList<PageLogLine> log) => log.FirstOrDefault(l => l.Stage == "Uploading");

    /// <summary>A "5.2 MB/s" style number: bytes over milliseconds.</summary>
    public static double MegabytesPerSecond(long bytes, double milliseconds) => milliseconds <= 0 ? 0 : bytes / 1048576.0 / (milliseconds / 1000.0);

    [GeneratedRegex(@"temperature:\s*(?<t>\d+)")]
    private static partial Regex TemperatureRegex();

    [GeneratedRegex(@"HTTP (?<m>[A-Z]+) (?<p>\S+) responded (?<s>\d{3})")]
    private static partial Regex RequestRegex();

    [GeneratedRegex(@"^(?<t>\d\d:\d\d:\d\d) (?<stage>Scanning|Fingerprinting|Checking|Uploading|WaitingForServer|Paused|Confirming) (?<i>\d+)/(?<n>\d+) (?<name>.*) (?<done>\d+)/(?<total>\d+) sent=(?<sent>\d+)\s*$")]
    private static partial Regex PageLogRegex();
}
