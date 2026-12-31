using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Which apps still have a card in the recent apps (<c>dumpsys activity recents</c>). Only the line of a task counts: another app's task can name
/// our package too (Android's "App info" page of our app, left there by an earlier step; 3.8 step C2, 2026-12-31).
/// </summary>
public static class RecentTasks
{
    /// <summary>True when the app has its own task, and also when the list cannot be read (it must never count as "swiped away").</summary>
    public static bool MayHaveTaskOf(string dumpsysRecents, string package)
    {
        if (!Regex.IsMatch(dumpsysRecents, @"\* Recent #\d+:"))
        {
            return true;
        }

        var name = Regex.Escape(package);
        return Regex.IsMatch(dumpsysRecents, $@"\* Recent #\d+: Task(Record)?\{{[^}}\r\n]*?(\bA=(\d+:)?{name}(?![\w.])|\bI={name}/)");
    }
}
