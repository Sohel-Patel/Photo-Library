using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>What <see cref="AppInFront.Read"/> found: is our app the window in front, and does it fill the whole display?</summary>
/// <param name="InFront">Our window has the focus (not the launcher, not another app's box).</param>
/// <param name="FillsDisplay">Our window's frame covers the whole display (within 2 px on every side).</param>
/// <param name="Detail">A short sentence for the report: who has the focus, and the two frames.</param>
public sealed record AppFront(bool InFront, bool FillsDisplay, string Detail)
{
    public bool Ok => InFront && FillsDisplay;
}

/// <summary>
/// Task 3.Re: before a screen is measured, the check makes sure OUR APP is the window in front and fills the display. On a busy emulator the
/// Pixel Launcher's own bar and dock (the "Taskbar" window) can show where the app should be, and then the colours behind the navigation
/// bar are the LAUNCHER's, not the app's. Such a screen is waited for; if it stays like that it is reported as "the app is not in front", not
/// as a colour problem. Pure reading of <c>dumpsys window</c>, tested without a device.
/// </summary>
public static partial class AppInFront
{
    /// <summary>
    /// <paramref name="dumpsysWindow"/> is the output of <c>dumpsys window</c> (it has the focus line); <paramref name="dumpsysWindows"/> is the
    /// output of <c>dumpsys window windows</c> (it has the frame of every window); <paramref name="package"/> is the app's package.
    /// Not in front when the focus is another window, or when our window is not listed.
    /// </summary>
    public static AppFront Read(string dumpsysWindow, string dumpsysWindows, string package)
    {
        var focus = Focus().Match(dumpsysWindow);
        var focused = focus.Success ? focus.Groups["title"].Value : "(nothing)";
        var inFront = focus.Success && focus.Groups["title"].Value.StartsWith(package + "/", StringComparison.Ordinal);

        var frames = OurFrames(dumpsysWindows, package);
        if (frames is null)
        {
            return new AppFront(inFront, false, $"focus: {focused}; the app's window is not listed");
        }

        var (frame, display) = frames.Value;
        var fills = Math.Abs(frame.Left - display.Left) <= 2 && Math.Abs(frame.Top - display.Top) <= 2
            && Math.Abs(frame.Right - display.Right) <= 2 && Math.Abs(frame.Bottom - display.Bottom) <= 2;
        return new AppFront(inFront, fills, $"focus: {focused}; the app's window {frame} on a display of {display}");
    }

    /// <summary>
    /// True when the picture of the screen is (almost) pure black everywhere: the app's window is in front but has not drawn anything yet, or the
    /// emulator's drawing failed (seen after a snapshot start). A real page always has text or a coloured background; the photo viewer is the
    /// one screen that is black on purpose, and the caller does not ask for it there. Samples every 8th pixel in both directions.
    /// </summary>
    public static bool IsBlank(PixelGrid grid)
    {
        var dark = 0;
        var total = 0;
        for (var y = 0; y < grid.Height; y += 8)
        {
            for (var x = 0; x < grid.Width; x += 8)
            {
                var (r, g, b) = grid.At(x, y);
                total++;
                if (r <= 6 && g <= 6 && b <= 6)
                {
                    dark++;
                }
            }
        }

        return total > 0 && dark >= total * 0.998;
    }

    /// <summary>The frame and the display of the app's window ("Frames: parent=... display=[0,0][1080,2424] frame=[0,0][1080,2424] ...").</summary>
    private static (ScreenRect Frame, ScreenRect Display)? OurFrames(string dump, string package)
    {
        foreach (Match window in WindowBlock().Matches(dump))
        {
            if (!window.Groups["title"].Value.StartsWith(package + "/", StringComparison.Ordinal))
            {
                continue;
            }

            var frames = Frames().Match(dump, window.Index);
            if (!frames.Success)
            {
                continue;
            }

            return (Rect(frames, "f"), Rect(frames, "d"));
        }

        return null;
    }

    private static ScreenRect Rect(Match match, string prefix)
    {
        int N(string part) => int.Parse(match.Groups[prefix + part].Value, CultureInfo.InvariantCulture);
        return new ScreenRect(N("l"), N("t"), N("r"), N("b"));
    }

    [GeneratedRegex(@"mCurrentFocus=Window\{\S+ u\d+ (?<title>[^}]+)\}")]
    private static partial Regex Focus();

    [GeneratedRegex(@"Window #\d+ Window\{\S+ u\d+ (?<title>[^}]+)\}:")]
    private static partial Regex WindowBlock();

    [GeneratedRegex(@"Frames: parent=\[[^\]]*\]\[[^\]]*\] display=\[(?<dl>-?\d+),(?<dt>-?\d+)\]\[(?<dr>-?\d+),(?<db>-?\d+)\] frame=\[(?<fl>-?\d+),(?<ft>-?\d+)\]\[(?<fr>-?\d+),(?<fb>-?\d+)\]")]
    private static partial Regex Frames();
}
