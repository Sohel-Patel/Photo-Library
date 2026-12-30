using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>What the Debug backup command <c>status</c> says (task 3.8c, check 3.8 parts B and C).</summary>
public sealed record BackupStatusView(
    string Phase, string Stage, int Item, int Items, string File, long Done, long Total, long Sent, string Pause, string Last, bool AppLocksHeld, string Network, string Battery, bool Charging)
{
    public bool IsIdle => Phase == "Idle";

    public bool IsPaused => Pause != "-";

    /// <summary>"Complete", "Stopped", "Failed", ... or "-" when no run has ended in this app session.</summary>
    public string LastKind => Last == "-" ? "-" : Last.Split(':')[0];

    public string LastMessage => Last.Contains(':', StringComparison.Ordinal) ? Last[(Last.IndexOf(':', StringComparison.Ordinal) + 1)..] : "";

    private static readonly Regex Pattern = new(
        @"phase=(?<phase>\S+) stage=(?<stage>\S+) item=(?<item>\d+)/(?<items>\d+) file=(?<file>\S+) done=(?<done>\d+)/(?<total>\d+) sent=(?<sent>\d+) pause=(?<pause>.*?) last=(?<last>.*?) appLocksHeld=(?<held>\w+) network=(?<net>\S+) battery=(?<bat>\S+) charging=(?<chg>\w+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static BackupStatusView? TryParse(string text)
    {
        var m = Pattern.Match(text);
        if (!m.Success)
        {
            return null;
        }

        static long Number(Group g) => long.Parse(g.Value, CultureInfo.InvariantCulture);
        return new BackupStatusView(
            m.Groups["phase"].Value, m.Groups["stage"].Value, (int)Number(m.Groups["item"]), (int)Number(m.Groups["items"]), m.Groups["file"].Value,
            Number(m.Groups["done"]), Number(m.Groups["total"]), Number(m.Groups["sent"]), m.Groups["pause"].Value, m.Groups["last"].Value,
            m.Groups["held"].Value == "True", m.Groups["net"].Value, m.Groups["bat"].Value, m.Groups["chg"].Value == "True");
    }
}

/// <summary>Reads what the SYSTEM says about the app's locks, service and notification (not what the app says about itself).</summary>
public static class BackupServiceProbe
{
    public const string LockTag = "PhotoLibrary:backup";

    /// <summary>True when <c>dumpsys power</c> lists our wake lock (a line with the tag and WAKE_LOCK).</summary>
    public static bool WakeLockHeld(string dumpsysPower) =>
        dumpsysPower.Split('\n').Any(line => line.Contains($"'{LockTag}'", StringComparison.Ordinal) && line.Contains("WAKE_LOCK", StringComparison.Ordinal));

    /// <summary>The name of the lock that the app holds only while it listens for announcements (task 4.9).</summary>
    public const string FindServerLockTag = "PhotoLibrary:find-server";

    /// <summary>
    /// True when <c>dumpsys wifi</c> lists the search's MulticastLock NOW: Android writes a held one as <c>Multicaster{tag uid=...}</c>. A line of a history
    /// (with the tag, but without that word) does not count.
    /// </summary>
    public static bool MulticastLockHeld(string dumpsysWifi) =>
        dumpsysWifi.Split('\n').Any(line => line.Trim().StartsWith("Multicaster{" + FindServerLockTag + " ", StringComparison.Ordinal));

    /// <summary>
    /// True when <c>dumpsys wifi</c> lists our Wi-Fi lock among the locks held right now. Only the "Locks held:" part counts: Android also
    /// keeps a history of locks that were taken and let go, which must not make a released lock look held.
    /// </summary>
    public static bool WifiLockHeld(string dumpsysWifi)
    {
        // The dump has several "Locks held:" parts ("Multicast Locks held:" too, and a counters part before the real list). Only the lines that
        // come right after an exact "Locks held:" header and look like a lock count, never a history.
        var inHeld = false;
        foreach (var raw in dumpsysWifi.Split('\n'))
        {
            var line = raw.Trim();
            if (line == "Locks held:")
            {
                inHeld = true;
                continue;
            }

            if (!inHeld)
            {
                continue;
            }

            if (line.StartsWith("WifiLock{", StringComparison.Ordinal))
            {
                if (line.Contains(LockTag, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (!line.StartsWith("Locks ", StringComparison.Ordinal))
            {
                inHeld = false; // the list ended
            }
        }

        return false;
    }

    /// <summary>The <c>foregroundServiceType</c> number of a service in <c>aapt2 dump xmltree</c> output of the APK's manifest (1 = dataSync), or null.</summary>
    public static int? ForegroundServiceType(string xmltree, string serviceName)
    {
        var at = xmltree.IndexOf(serviceName, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var m = Regex.Match(xmltree[at..], @"foregroundServiceType(?:\([^)]*\))?=(?:\(type 0x[0-9a-f]+\))?0x(?<v>[0-9a-f]+)");
        return m.Success ? Convert.ToInt32(m.Groups["v"].Value, 16) : null;
    }

    /// <summary>The part of <c>dumpsys notification</c> that belongs to one of our notifications (the "NotificationRecord" block with our package and id), or null.</summary>
    public static string? NotificationBlock(string dumpsysNotification, string package, int id)
    {
        var blocks = Regex.Split(dumpsysNotification, @"(?=\n\s*NotificationRecord\()");

        // Only the record's own first line counts: Android 10 lists the notifications that are gone ("Archive") behind the last record.
        return blocks.FirstOrDefault(b => b.TrimStart().Split('\n')[0] is var record && record.StartsWith("NotificationRecord(", StringComparison.Ordinal)
            && Regex.IsMatch(record, $@"\bpkg={Regex.Escape(package)}\s") && Regex.IsMatch(record, $@"\bid={id}\b"));
    }

    /// <summary>Android's download app: it posts the "Download complete" notices of the downloads the checks make (check 3.3).</summary>
    public const string DownloadsPackage = "com.android.providers.downloads";

    /// <summary>
    /// The keys of every notification of <paramref name="package"/> in <c>dumpsys notification --noredact</c> (for <c>cmd notification snooze</c>).
    /// A key ends with ": " ("...|10105: Notification(" ); a group key has colons inside it ("g:Aggregate_AlertingSection"), never ": ".
    /// </summary>
    public static IReadOnlyList<string> NotificationKeys(string dumpsysNotification, string package) =>
        Regex.Matches(dumpsysNotification, @"NotificationRecord\([^)\n]*?pkg=(?<pkg>\S+)[^\n]*? key=(?<key>.+?):\s")
            .Where(m => m.Groups["pkg"].Value == package)
            .Select(m => m.Groups["key"].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>The shell command that hides one notification for <paramref name="milliseconds"/> (it comes back by itself; nothing is deleted).</summary>
    public static string SnoozeCommand(string key, int milliseconds) =>
        string.Create(CultureInfo.InvariantCulture, $"cmd notification snooze --for {milliseconds} '{key.Replace("'", "", StringComparison.Ordinal)}'");

    /// <summary>
    /// The centre of the small "Expand" arrow of the folded notification whose title is <paramref name="title"/>, from a <c>uiautomator dump</c> of
    /// the shade (gate 3.9c: Android 16 folds a quiet notification, and its Stop button only shows after this arrow is tapped). The arrow is the node
    /// <c>android:id/expand_button</c> (or one described as "Expand") whose top-to-bottom range holds the middle of the title line. Null when the title
    /// or such an arrow is not there.
    /// </summary>
    public static (int X, int Y)? ExpandArrowFor(string uiautomatorXml, string title)
    {
        if (CenterOfNode(uiautomatorXml, title) is not { } titleCentre)
        {
            return null;
        }

        foreach (Match node in Regex.Matches(uiautomatorXml, "<node [^>]*>"))
        {
            var attrs = node.Value;
            var isArrow = Regex.IsMatch(attrs, @"resource-id=""[^""]*:id/expand_button""") || Regex.IsMatch(attrs, @"content-desc=""Expand""");
            var b = Regex.Match(attrs, @"bounds=""\[(?<l>\d+),(?<t>\d+)\]\[(?<r>\d+),(?<b>\d+)\]""");
            if (!isArrow || !b.Success)
            {
                continue;
            }

            static int N(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);
            int left = N(b.Groups["l"]), top = N(b.Groups["t"]), right = N(b.Groups["r"]), bottom = N(b.Groups["b"]);
            if (top <= titleCentre.Y && titleCentre.Y <= bottom && left > titleCentre.X)
            {
                return ((left + right) / 2, (top + bottom) / 2);
            }
        }

        return null;
    }

    /// <summary>The centre of the first node whose text is <paramref name="text"/> (any case), from a <c>uiautomator dump</c>. Null when there is none.</summary>
    public static (int X, int Y)? CenterOfNode(string uiautomatorXml, string text)
    {
        foreach (Match node in Regex.Matches(uiautomatorXml, "<node [^>]*>"))
        {
            var attrs = node.Value;
            var t = Regex.Match(attrs, "text=\"(?<t>[^\"]*)\"");
            var b = Regex.Match(attrs, @"bounds=""\[(?<l>\d+),(?<t>\d+)\]\[(?<r>\d+),(?<b>\d+)\]""");
            if (t.Success && b.Success && string.Equals(t.Groups["t"].Value, text, StringComparison.OrdinalIgnoreCase))
            {
                static int N(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);
                return ((N(b.Groups["l"]) + N(b.Groups["r"])) / 2, (N(b.Groups["t"]) + N(b.Groups["b"])) / 2);
            }
        }

        return null;
    }
}
