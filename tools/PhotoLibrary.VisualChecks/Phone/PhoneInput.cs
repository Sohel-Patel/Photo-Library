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

    /// <summary>The adb arguments that make the phone's port <paramref name="phonePort"/> lead to the port <paramref name="pcPort"/> on this computer.</summary>
    public static IReadOnlyList<string> ReverseArguments(int phonePort, int pcPort) =>
        ["reverse", $"tcp:{phonePort}", $"tcp:{pcPort}"];

    /// <summary>The adb arguments that take one such link away again. Only this one port: links of other tools stay.</summary>
    public static IReadOnlyList<string> RemoveReverseArguments(int phonePort) =>
        ["reverse", "--remove", $"tcp:{phonePort}"];

    /// <summary>The package of the window that has the focus, from "dumpsys window" (null when nothing can be read).</summary>
    public static string? FocusedPackage(string dumpsysWindowOutput)
    {
        var match = FocusRegex().Match(dumpsysWindowOutput);
        return match.Success ? match.Groups[1].Value : null;
    }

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

    [GeneratedRegex(@"mCurrentFocus=Window\{[0-9a-f]+ u\d+ ([^/\s}]+)")]
    private static partial Regex FocusRegex();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{8,}")]
    private static partial Regex JwtRegex();
}
