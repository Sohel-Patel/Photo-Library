using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Android's "&lt;app&gt; isn't responding" box over the app (task 3.Rc-1). On the busy emulator, right after a navigation switch, the HOME
/// screen (Pixel Launcher) hangs for a while and Android puts this box over everything; Back does not close it. The check presses its
/// "Wait" button: that closes the box and leaves every app running (never "Close app"). Pure reading here, tested without a device.
/// </summary>
public static partial class SystemDialogs
{
    /// <summary>The package of the app that is not responding, when its box has the focus (<c>dumpsys window</c>); otherwise null.</summary>
    public static string? NotRespondingPackage(string dumpsysWindow)
    {
        var match = NotRespondingFocus().Match(dumpsysWindow);
        return match.Success ? match.Groups["package"].Value : null;
    }

    /// <summary>The middle of the box's "Wait" button (<c>android:id/aerr_wait</c>) in a <c>uiautomator dump</c>, or null when there is none.</summary>
    public static (int X, int Y)? WaitButton(string uiautomatorXml)
    {
        var match = WaitButtonNode().Match(uiautomatorXml);
        if (!match.Success)
        {
            return null;
        }

        int N(string name) => int.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture);
        return ((N("l") + N("r")) / 2, (N("t") + N("b")) / 2);
    }

    [GeneratedRegex(@"mCurrentFocus=Window\{\S+ u\d+ Application Not Responding: (?<package>[\w.]+)\}")]
    private static partial Regex NotRespondingFocus();

    [GeneratedRegex(@"resource-id=""android:id/aerr_wait""[^>]*?bounds=""\[(?<l>\d+),(?<t>\d+)\]\[(?<r>\d+),(?<b>\d+)\]""")]
    private static partial Regex WaitButtonNode();
}
