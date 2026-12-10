using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Small, testable pieces for typing on the phone and for the links between the phone and this computer. Nothing here
/// starts a process: <see cref="PhoneApp"/> sends these texts and argument lists to adb.
/// </summary>
public static partial class PhoneInput
{
    /// <summary>
    /// The text as ONE safe argument for <c>adb shell input text</c>. adb gives the text to the phone's shell, which would
    /// act on characters like <c>&amp;</c>, <c>(</c>, <c>;</c>, <c>'</c> or a space. So the whole text is put in single quotes
    /// (a quote inside becomes <c>'\''</c>), and a space becomes <c>%s</c>, which is what "input text" turns back into a space.
    /// Only plain ASCII can be typed this way; anything else is refused.
    /// </summary>
    public static string EscapeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Any(character => character is < ' ' or > '~'))
        {
            throw new VisualCheckException("Only plain letters, digits and signs can be typed on the phone with adb.");
        }

        return "'" + text.Replace(' ', '\u0001').Replace("'", "'\\''").Replace("\u0001", "%s") + "'";
    }

    /// <summary>The name of the Debug-only file that takes the place of the camera (<c>DebugScanFile</c> in the app).</summary>
    public const string ScanFileName = "pairing-scan.txt";

    /// <summary>
    /// The shell script that writes <paramref name="text"/> into the Debug app's scan file (<c>files/pairing-scan.txt</c>), for
    /// <c>adb shell run-as com.suhel.photos sh -c '&lt;script&gt;'</c>. The script goes inside single quotes, so the text must not hold one,
    /// and it holds no line break. Every character that is not a letter, a digit or one of <c>. _ : / = -</c> gets a backslash, so the phone's
    /// shell reads it as plain text (a QR text has <c>#</c>, <c>&amp;</c> and <c>%</c>, which a shell would act on).
    /// </summary>
    public static string ScanFileScript(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Any(character => character is < ' ' or > '~' or '\''))
        {
            throw new VisualCheckException("The scan file text can only hold plain visible characters, no line break and no single quote.");
        }

        var escaped = new System.Text.StringBuilder();
        foreach (var character in text)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '/' or '=' or '-'))
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return $"mkdir -p files; printf %s {escaped} > files/{ScanFileName}";
    }

    /// <summary>The adb arguments that make the phone's port <paramref name="phonePort"/> lead to the port <paramref name="pcPort"/> on this computer.</summary>
    public static IReadOnlyList<string> ReverseArguments(int phonePort, int pcPort) =>
        ["reverse", $"tcp:{phonePort}", $"tcp:{pcPort}"];

    /// <summary>The adb arguments that take one such link away again. Only this one port: links of other tools stay.</summary>
    public static IReadOnlyList<string> RemoveReverseArguments(int phonePort) =>
        ["reverse", "--remove", $"tcp:{phonePort}"];

    /// <summary>Android's key code of the Back key (<c>KEYCODE_BACK</c>).</summary>
    public const int BackKeyCode = 4;

    /// <summary>The adb arguments that press the real Back key (the same key event the phone's own Back button sends).</summary>
    public static IReadOnlyList<string> BackKeyArguments { get; } =
        ["shell", "input", "keyevent", BackKeyCode.ToString(System.Globalization.CultureInfo.InvariantCulture)];

    /// <summary>
    /// The adb arguments for a finger that goes down at the first point, moves in a straight line to the second and lifts after
    /// <paramref name="durationMs"/>. Real screen pixels. A short duration (about 150 ms) is a fling; a longer one (400 ms or more) is a slow swipe.
    /// </summary>
    public static IReadOnlyList<string> SwipeArguments(int fromX, int fromY, int toX, int toY, int durationMs)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return ["shell", "input", "swipe", fromX.ToString(inv), fromY.ToString(inv), toX.ToString(inv), toY.ToString(inv), durationMs.ToString(inv)];
    }

    /// <summary>
    /// The adb arguments for ONE step of a finger that is held on the screen: <c>DOWN</c>, <c>MOVE</c> or <c>UP</c> at a real screen pixel
    /// (<c>input motionevent</c>, Android 12 and later). Unlike <c>input swipe</c> the finger stays where it is between two calls, so the
    /// check can look at the page while the finger is still down.
    /// </summary>
    public static IReadOnlyList<string> MotionEventArguments(string action, int x, int y)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return ["shell", "input", "motionevent", action, x.ToString(inv), y.ToString(inv)];
    }

    /// <summary>Android's key code of the keyboard / d-pad arrow to the right (<c>KEYCODE_DPAD_RIGHT</c>): the page sees the Right arrow key.</summary>
    public const int DpadRightKeyCode = 22;

    /// <summary>Android's key code of the arrow to the left (<c>KEYCODE_DPAD_LEFT</c>).</summary>
    public const int DpadLeftKeyCode = 21;

    /// <summary>The adb arguments that press one key (a real key event, like a keyboard connected to the phone).</summary>
    public static IReadOnlyList<string> KeyEventArguments(int keyCode) =>
        ["shell", "input", "keyevent", keyCode.ToString(System.Globalization.CultureInfo.InvariantCulture)];

    /// <summary>
    /// Looks for one file in the answer of <c>ls -l /sdcard/Download/</c>. Gives its name and size in bytes, or null when it is not listed.
    /// A line looks like <c>-rw-rw---- 1 u0_a287 media_rw 378657 2026-12-07 10:11 IMG_4650.JPG</c>; a name may have spaces.
    /// </summary>
    public static (string Name, long Size)? FindFile(string lsOutput, string fileName)
    {
        foreach (var line in lsOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = LsLineRegex().Match(line);
            if (match.Success && match.Groups[2].Value == fileName)
            {
                return (fileName, long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return null;
    }

    /// <summary>The package of the window that has the focus, from "dumpsys window" (null when nothing can be read).</summary>
    public static string? FocusedPackage(string dumpsysWindowOutput)
    {
        var match = FocusRegex().Match(dumpsysWindowOutput);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// True when the "stay_on_while_plugged_in" setting keeps the screen on while a USB cable is plugged in. The value is a sum:
    /// 1 = charger (AC), 2 = USB, 4 = wireless (so 7 = all). Anything that cannot be read is "no".
    /// </summary>
    public static bool StayAwakeCoversUsb(string setting) =>
        int.TryParse(setting.Trim(), out var value) && (value & 2) != 0;

    /// <summary>True when "dumpsys input_method" says the on-screen keyboard is showing.</summary>
    public static bool KeyboardShown(string dumpsysInputMethodOutput) =>
        dumpsysInputMethodOutput.Contains("mInputShown=true", StringComparison.Ordinal);

    /// <summary>
    /// A file of the Debug build's "fast deployment" (<c>files/.__override__/...</c>: the program's own DLLs, which also hold
    /// words like "accessToken" as code). It is not data the app keeps, so the scan for secrets leaves it out.
    /// </summary>
    public static bool IsDeploymentFile(string relativeName) =>
        relativeName.Replace('\\', '/').StartsWith("files/.__override__/", StringComparison.Ordinal);

    /// <summary>
    /// What is wrong with the app's saved files, in plain words (an empty list = nothing wrong). A file is wrong when it holds a
    /// JWT access token (they start with <c>eyJ</c>), a token property name (the tokens are stored as JSON, so a plain one
    /// would show them), or the password.
    /// </summary>
    public static IReadOnlyList<string> FindSecrets(IReadOnlyDictionary<string, byte[]> files, string password)
    {
        var problems = new List<string>();
        foreach (var (name, bytes) in files)
        {
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            if (JwtRegex().IsMatch(text))
            {
                problems.Add($"{name} holds an access token in plain text");
            }

            if (text.Contains("accessToken", StringComparison.OrdinalIgnoreCase) || text.Contains("refreshToken", StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{name} holds token data in plain text");
            }

            if (password.Length > 0 && text.Contains(password, StringComparison.Ordinal))
            {
                problems.Add($"{name} holds the password");
            }
        }

        return problems;
    }

    [GeneratedRegex(@"^\S+\s+\d+\s+\S+\s+\S+\s+(\d+)\s+\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}\s+(.+)$")]
    private static partial Regex LsLineRegex();

    [GeneratedRegex(@"mCurrentFocus=Window\{[0-9a-f]+ u\d+ ([^/\s}]+)")]
    private static partial Regex FocusRegex();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{8,}")]
    private static partial Regex JwtRegex();
}
