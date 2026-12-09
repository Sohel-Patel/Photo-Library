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

    /// <summary>The keyboard (the "ime" inset), only while it is shown. Null when it is hidden or not listed.</summary>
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

            var rect = new ScreenRect(
                int.Parse(match.Groups["l"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["t"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["r"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture));
            if (rect.Right > rect.Left && rect.Bottom > rect.Top)
            {
                return rect;
            }
        }

        return null;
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

    [GeneratedRegex(@"type=(?<type>\w+) frame=\[(?<l>-?\d+),(?<t>-?\d+)\]\[(?<r>-?\d+),(?<b>-?\d+)\](?: visible=(?<visible>true|false))?")]
    private static partial Regex InsetLine();

    [GeneratedRegex(@"DisplayCutout\{.*?boundingRect=\{Bounds=\[(?<bounds>[^\]]*)\]")]
    private static partial Regex CutoutLine();

    [GeneratedRegex(@"Rect\((?<l>-?\d+), (?<t>-?\d+) - (?<r>-?\d+), (?<b>-?\d+)\)")]
    private static partial Regex BoundsRect();
}
