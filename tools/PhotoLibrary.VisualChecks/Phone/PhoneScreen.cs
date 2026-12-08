using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>A rectangle on the phone screen, in real pixels.</summary>
public sealed record ScreenRect(int Left, int Top, int Right, int Bottom);

/// <summary>Reading what Android prints about the screen, and turning page positions into screen positions.</summary>
public static class PhoneScreen
{
    /// <summary>True when "dumpsys window" says the lock screen is showing.</summary>
    public static bool IsLocked(string dumpsysWindowOutput) =>
        dumpsysWindowOutput.Contains("isKeyguardShowing=true", StringComparison.Ordinal);

    /// <summary>
    /// The status bar height in pixels. Android 14 and later print "type=statusBars frame=[0,0][1080,99]"; Android 13 and older print
    /// "type=ITYPE_STATUS_BAR frame=[0,0][1080,118]". Null when neither line is there (the caller must NOT take that as "no status bar").
    /// </summary>
    public static int? StatusBarHeight(string dumpsysWindowOutput)
    {
        var match = Regex.Match(dumpsysWindowOutput, @"type=(?:statusBars|ITYPE_STATUS_BAR) frame=\[\d+,\d+\]\[\d+,(\d+)\]");
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Where the app's WebView is on the screen, from "uiautomator dump". Null when no WebView is shown.</summary>
    public static ScreenRect? WebViewPlace(string uiAutomatorDump)
    {
        var match = Regex.Match(uiAutomatorDump, @"class=""android\.webkit\.WebView""[^>]*?bounds=""\[(\d+),(\d+)\]\[(\d+),(\d+)\]""");
        return match.Success
            ? new ScreenRect(
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>
    /// The screen pixel to tap for a point of the page. The page measures in CSS pixels; the screen in real pixels:
    /// real = CSS x pixel ratio, plus the place where the WebView starts on the screen.
    /// </summary>
    public static (int X, int Y) TapPoint(double cssX, double cssY, double pixelRatio, ScreenRect webView) =>
        ((int)Math.Round((cssX * pixelRatio) + webView.Left), (int)Math.Round((cssY * pixelRatio) + webView.Top));
}
