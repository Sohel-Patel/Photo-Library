using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// The status bar, the navigation bar, the camera cut-outs and the keyboard, read from <c>dumpsys window</c> (task 3.R). Android 13 and
/// older print <c>type=ITYPE_STATUS_BAR frame=[0,0][1080,118] visible=true</c>; Android 14 and newer print
/// <c>type=statusBars frame=...</c>. Both are read here. A bar that cannot be read is null: the caller must say so, never take it as "no bar".
/// </summary>
public static partial class ScreenInsets
{
    public static ScreenRect? StatusBar(string dumpsysWindow) => Frame(dumpsysWindow, "ITYPE_STATUS_BAR", "statusBars");

    public static ScreenRect? NavigationBar(string dumpsysWindow) => Frame(dumpsysWindow, "ITYPE_NAVIGATION_BAR", "navigationBars");

    /// <summary>
    /// The keyboard (the "ime" inset), only while it is shown. Null when it is hidden or not listed. Android 16 writes
    /// <c>type=ime frame=[0,1541][1080,2424] visibleFrame=[0,1541][1080,2424] visible=true</c> (the <c>visibleFrame</c> part is new; task
    /// 3.Rc-1: without it the keyboard was never found on Android 16). When there is a <c>visibleFrame</c>, that is the part you see.
    /// </summary>
    public static ScreenRect? Keyboard(string dumpsysWindow) => Frame(dumpsysWindow, "ITYPE_IME", "ime");

    private static ScreenRect? Frame(string dumpsys, string oldName, string newName)
    {
        foreach (Match match in InsetLine().Matches(dumpsys))
        {
            var type = match.Groups["type"].Value;
            if ((type != oldName && type != newName) || match.Groups["visible"].Value != "true")
            {
                continue;
            }

            var prefix = match.Groups["vl"].Success ? "v" : "";
            var rect = new ScreenRect(
                int.Parse(match.Groups[prefix + "l"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[prefix + "t"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[prefix + "r"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[prefix + "b"].Value, CultureInfo.InvariantCulture));
            if (rect.Right > rect.Left && rect.Bottom > rect.Top)
            {
                return rect;
            }
        }

        return null;
    }

    /// <summary>
    /// The way the screen REALLY stands now, from the <c>DisplayRotation</c> block of <c>dumpsys window displays</c>
    /// (<c>mRotation=1 mDeferredRotationPauseCount=0</c>): 0 = upright, 1 = on its side (90 degrees), 2, 3. Null when it cannot be read.
    /// NOT <c>mCurrentRotation=ROTATION_90</c> in the same block: that is the motion sensor's guess (<c>WindowOrientationListener</c>), not the
    /// screen (task 3.Rc-1: reading it made the check believe a screen on its side was upright). The setting <c>user_rotation</c> changes at
    /// once, but Android turns the screen later, and not at all while a window that asks for a fixed way up (the home screen) is in front.
    /// </summary>
    public static int? CurrentRotation(string dumpsysWindowDisplays)
    {
        var match = RotationLine().Match(dumpsysWindowDisplays);
        return match.Success ? int.Parse(match.Groups["rotation"].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// The room Android's frame keeps free on the left and the right of the app, in screen pixels: the camera (the cut-out's own
    /// <c>insets=Rect(94, 0 - 0, 0)</c>) and a navigation bar that stands on a side (the 3-button bar of a phone on its side). The app's page is
    /// the screen width minus this (task 3.Rc-1: on its side the Pixel 9's camera takes 94 px on the left, so P7 is 753 dp wide, not 800).
    /// </summary>
    public static (int Left, int Right) SideRoom(string dumpsysWindow, int screenWidth)
    {
        var left = 0;
        var right = 0;
        var cutout = CutoutInsetsLine().Match(dumpsysWindow);
        if (cutout.Success)
        {
            left = int.Parse(cutout.Groups["l"].Value, CultureInfo.InvariantCulture);
            right = int.Parse(cutout.Groups["r"].Value, CultureInfo.InvariantCulture);
        }

        if (NavigationBar(dumpsysWindow) is { } bar && bar.Bottom - bar.Top > bar.Right - bar.Left)
        {
            if (bar.Left <= 0)
            {
                left = Math.Max(left, bar.Right);
            }
            else if (bar.Right >= screenWidth)
            {
                right = Math.Max(right, screenWidth - bar.Left);
            }
        }

        return (left, right);
    }

    /// <summary>
    /// The camera cut-outs (holes, notches) in screen pixels, from <c>mDisplayCutout=DisplayCutout{... boundingRect={Bounds=[Rect(l, t - r, b), ...]}</c>
    /// (one rectangle per screen edge; an empty one is "0, 0 - 0, 0"). Empty list = no camera shape on the screen, or not readable.
    /// </summary>
    public static IReadOnlyList<ScreenRect> Cutouts(string dumpsysWindow)
    {
        var line = CutoutLine().Match(dumpsysWindow);
        if (!line.Success)
        {
            return [];
        }

        var rects = new List<ScreenRect>();
        foreach (Match match in BoundsRect().Matches(line.Groups["bounds"].Value))
        {
            var rect = new ScreenRect(
                int.Parse(match.Groups["l"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["t"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["r"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture));
            if (rect.Right > rect.Left && rect.Bottom > rect.Top)
            {
                rects.Add(rect);
            }
        }

        return rects;
    }

    [GeneratedRegex(@"type=(?<type>\w+) frame=\[(?<l>-?\d+),(?<t>-?\d+)\]\[(?<r>-?\d+),(?<b>-?\d+)\](?: visibleFrame=\[(?<vl>-?\d+),(?<vt>-?\d+)\]\[(?<vr>-?\d+),(?<vb>-?\d+)\])?(?: visible=(?<visible>true|false))?")]
    private static partial Regex InsetLine();

    [GeneratedRegex(@"\bmRotation=(?<rotation>[0-3]) mDeferredRotationPauseCount=")]
    private static partial Regex RotationLine();

    [GeneratedRegex(@"mDisplayCutout=DisplayCutout\{insets=Rect\((?<l>-?\d+), (?<t>-?\d+) - (?<r>-?\d+), (?<b>-?\d+)\)")]
    private static partial Regex CutoutInsetsLine();

    [GeneratedRegex(@"DisplayCutout\{.*?boundingRect=\{Bounds=\[(?<bounds>[^\]]*)\]")]
    private static partial Regex CutoutLine();

    [GeneratedRegex(@"Rect\((?<l>-?\d+), (?<t>-?\d+) - (?<r>-?\d+), (?<b>-?\d+)\)")]
    private static partial Regex BoundsRect();
}
