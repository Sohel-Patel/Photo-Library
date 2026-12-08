using System.Globalization;
using System.Text;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Two real fingers on the phone's touch screen (task 3.3f-2). <c>adb shell input</c> can only press ONE finger, so a pinch is made with
/// Android's own <c>uinput</c> tool (Android 14 and later; no root): it makes a virtual touch screen for a moment and presses and moves two
/// fingers on it through Android's normal input system, so the WebView sees real touches with real pointer events. This class only
/// builds the text <c>uinput</c> reads (a stream of JSON objects, one per line); nothing here talks to a phone.
/// Event numbers are Linux's: EV_SYN 0, EV_KEY 1, EV_ABS 3; ABS_MT_SLOT 47, ABS_MT_POSITION_X 53, ABS_MT_POSITION_Y 54,
/// ABS_MT_TRACKING_ID 57; BTN_TOUCH 330; the setup codes UI_SET_EVBIT 100, UI_SET_KEYBIT 101, UI_SET_ABSBIT 103, UI_SET_PROPBIT 110
/// (INPUT_PROP_DIRECT 1: a touch screen, not a touch pad).
/// </summary>
public static class PhoneTouch
{
    /// <summary>How long <c>uinput</c> waits after it made the touch screen, before the first finger goes down.</summary>
    public const int SetUpMs = 700;

    /// <summary>One pinch: two fingers on one horizontal line, centred on a point, moving apart (or together) in equal steps.</summary>
    /// <param name="DisplayWidth">The phone screen's width in pixels (the virtual touch screen covers the whole screen, 1 unit = 1 pixel).</param>
    /// <param name="DisplayHeight">The phone screen's height in pixels.</param>
    /// <param name="CenterX">Where the middle between the fingers is, in screen pixels.</param>
    /// <param name="CenterY">Same, up and down.</param>
    /// <param name="StartGap">How far apart the fingers go down, in pixels.</param>
    /// <param name="EndGap">How far apart they are at the end of the move.</param>
    /// <param name="Steps">How many moves there are between.</param>
    /// <param name="StepMs">The time between two moves.</param>
    /// <param name="HoldMs">How long both fingers stay on the screen after the last move (the check looks at the page then).</param>
    public sealed record Pinch(int DisplayWidth, int DisplayHeight, int CenterX, int CenterY, int StartGap, int EndGap, int Steps, int StepMs, int HoldMs);

    /// <summary>How the check presses two fingers on a phone.</summary>
    public enum PinchMethod
    {
        /// <summary>Plan A: Android's <c>uinput</c> tool makes a virtual touch screen, so the WebView sees real touches.</summary>
        RealFingers,

        /// <summary>Plan B: Chrome DevTools <c>Input.dispatchTouchEvent</c> sent through the WebView's debug link. The page gets real touch
        /// events with two points (the same ones as a finger), but they do not pass through Android's input system.</summary>
        DebugLinkTouchEvents,
    }

    /// <summary>The first Android API level that has <c>uinput</c> with JSON scripts: Android 14.</summary>
    public const int FirstApiWithUinput = 34;

    /// <summary>Plan A on Android 14 and newer, Plan B on older phones. <c>PL_CHECK_PINCH=link</c> or <c>=real</c> forces one (for comparing the two).</summary>
    public static PinchMethod ChoosePinchMethod(int apiLevel, string? forced = null) => forced?.Trim().ToLowerInvariant() switch
    {
        "link" => PinchMethod.DebugLinkTouchEvents,
        "real" => PinchMethod.RealFingers,
        _ => apiLevel >= FirstApiWithUinput ? PinchMethod.RealFingers : PinchMethod.DebugLinkTouchEvents,
    };

    /// <summary>The distance between the two fingers after each move: equal steps from the start gap to the end gap (the last one is the end gap).</summary>
    public static IReadOnlyList<int> GapsOf(int startGap, int endGap, int steps) =>
        [.. Enumerable.Range(1, steps).Select(step => startGap + ((endGap - startGap) * step / steps))];

    /// <summary>The text for <c>uinput</c>: make the touch screen, two fingers down, move, hold, both lift.</summary>
    public static string PinchScript(Pinch pinch)
    {
        if (pinch.Steps < 1 || pinch.StartGap < 1 || pinch.EndGap < 1)
        {
            throw new ArgumentException("A pinch needs at least one step and fingers that do not touch.", nameof(pinch));
        }

        var text = new StringBuilder();
        void Line(string json) => text.Append(json).Append('\n');
        static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
        static string Abs(int code, int max) =>
            $"{{\"code\":{Number(code)},\"info\":{{\"value\":0,\"minimum\":0,\"maximum\":{Number(max)},\"fuzz\":0,\"flat\":0,\"resolution\":0}}}}";

        // The touch screen: it can press two fingers (slots 0 and 1) and covers the whole screen.
        Line("{\"id\":1,\"command\":\"register\",\"name\":\"PhotoLibrary check touch screen\",\"bus\":\"usb\",\"vid\":6353,\"pid\":19968,"
            + "\"configuration\":[{\"type\":100,\"data\":[1,3]},{\"type\":101,\"data\":[330]},{\"type\":103,\"data\":[47,53,54,57]},{\"type\":110,\"data\":[1]}],"
            + $"\"abs_info\":[{Abs(47, 9)},{Abs(53, pinch.DisplayWidth - 1)},{Abs(54, pinch.DisplayHeight - 1)},{Abs(57, 65535)}]}}");
        Line($"{{\"id\":1,\"command\":\"delay\",\"duration\":{Number(SetUpMs)}}}");

        // One frame = both fingers at their places (a "sync" ends it). The first frame also presses BTN_TOUCH.
        string Frame(int gap, bool firstFrame) =>
            $"3,47,0, 3,57,1, 3,53,{Number(pinch.CenterX - (gap / 2))}, 3,54,{Number(pinch.CenterY)}, "
            + $"3,47,1, 3,57,2, 3,53,{Number(pinch.CenterX + (gap / 2))}, 3,54,{Number(pinch.CenterY)}, "
            + (firstFrame ? "1,330,1, " : "") + "0,0,0";

        Line($"{{\"id\":1,\"command\":\"inject\",\"events\":[{Frame(pinch.StartGap, firstFrame: true)}]}}");
        foreach (var gap in GapsOf(pinch.StartGap, pinch.EndGap, pinch.Steps))
        {
            Line($"{{\"id\":1,\"command\":\"delay\",\"duration\":{Number(pinch.StepMs)}}}");
            Line($"{{\"id\":1,\"command\":\"inject\",\"events\":[{Frame(gap, firstFrame: false)}]}}");
        }

        Line($"{{\"id\":1,\"command\":\"delay\",\"duration\":{Number(pinch.HoldMs)}}}");

        // Both fingers lift (tracking id -1), then BTN_TOUCH is released; a moment later the touch screen goes away.
        Line("{\"id\":1,\"command\":\"inject\",\"events\":[3,47,0, 3,57,-1, 3,47,1, 3,57,-1, 1,330,0, 0,0,0]}");
        Line("{\"id\":1,\"command\":\"delay\",\"duration\":400}");
        return text.ToString();
    }

    /// <summary>The phone's display size from the answer of <c>adb shell wm size</c> ("Physical size: 1080x2340", or "Override size: ..." as well). Null if not found.</summary>
    public static (int Width, int Height)? DisplaySize(string wmSizeOutput)
    {
        // An "Override size" is what is really drawn; it comes last.
        var match = System.Text.RegularExpressions.Regex.Matches(wmSizeOutput, @"(\d+)x(\d+)").LastOrDefault();
        return match is null
            ? null
            : (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>The app's total memory in KB from <c>dumpsys meminfo &lt;package&gt;</c> ("TOTAL PSS: 123456" or the older "TOTAL  123456 ..."). Null if not found.</summary>
    public static long? TotalMemoryKb(string meminfoOutput)
    {
        var match = System.Text.RegularExpressions.Regex.Match(meminfoOutput, @"TOTAL PSS:\s+(\d+)")
            is { Success: true } modern ? modern : System.Text.RegularExpressions.Regex.Match(meminfoOutput, @"^\s*TOTAL\s+(\d+)", System.Text.RegularExpressions.RegexOptions.Multiline);
        return match.Success ? long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }
}
