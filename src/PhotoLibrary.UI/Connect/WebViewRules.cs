using System.Globalization;

namespace PhotoLibrary.UI.Connect;

/// <summary>Whether the phone's Android System WebView can run the app's pages.</summary>
public enum WebViewState
{
    /// <summary>New enough, or not known (then the app just tries: a wrong message would be worse than none).</summary>
    Fine,

    /// <summary>Too old: the page would not start. The app shows a plain native message instead.</summary>
    TooOld,
}

/// <summary>
/// The old-WebView rule (task 3.8d, owner decision of 2026-12-11). The app's pages run inside Android System WebView, which Google Play
/// updates; a phone that never updated it (an old Android 10 phone) has a WebView the page cannot start in. Measured: version 74 does not
/// run Blazor's script (it needs Chrome 80 or newer); version 133 (Android 16 emulator) and 139 (the Oppo) run it. Plain C#, so the rule and
/// the words are tested on the PC; the phone only reads the version and draws the message.
/// </summary>
public static class WebViewRules
{
    /// <summary>The oldest WebView (the Chrome version it is made from) that runs the app's pages.</summary>
    public const int MinimumMajorVersion = 80;

    public const string Title = "Update Android System WebView";

    public const string Message =
        "PhotoLibrary shows its pages with Android System WebView, and the version on this phone is too old to do that. " +
        "Update it in the Play Store, then open PhotoLibrary again.";

    public const string UpdateButton = "Open the Play Store";

    public const string CouldNotOpen = "The Play Store could not be opened. Open it yourself and search for \"Android System WebView\".";

    /// <summary>The Play Store page of Android System WebView (the package id <c>com.google.android.webview</c>).</summary>
    public const string PackageId = "com.google.android.webview";

    public static string PlayStoreAddress => $"market://details?id={PackageId}";

    public static string WebAddress => $"https://play.google.com/store/apps/details?id={PackageId}";

    /// <summary>The first number of a WebView version name ("133.0.6943.137" gives 133), or null when it is empty or not a number.</summary>
    public static int? MajorVersion(string? versionName)
    {
        if (string.IsNullOrWhiteSpace(versionName))
        {
            return null;
        }

        var text = versionName.Trim();
        var end = 0;
        while (end < text.Length && char.IsAsciiDigit(text[end]))
        {
            end++;
        }

        return end > 0 && int.TryParse(text[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;
    }

    /// <summary>Too old only when the version is known and below <see cref="MinimumMajorVersion"/>.</summary>
    public static WebViewState Check(string? versionName) =>
        MajorVersion(versionName) is { } major && major < MinimumMajorVersion ? WebViewState.TooOld : WebViewState.Fine;
}
