using Android.OS;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile;

/// <summary>
/// Reads the version of the phone's Android System WebView (task 3.8d). The pages of the app run inside it; the rule "is it too old?" and
/// all the words are in <see cref="WebViewRules"/> (plain C#, tested). A version that cannot be read counts as fine: the app then just tries.
/// </summary>
public static class WebViewCheck
{
    /// <summary>The installed WebView's version name, for example "133.0.6943.137"; null when this phone does not say.</summary>
    public static string? InstalledVersion()
    {
#if DEBUG
        // The phone check pretends an old version (see DebugWebViewPretend).
        if (DebugWebView.DebugWebViewPretend.VersionFrom(FileSystem.AppDataDirectory) is { Length: > 0 } pretended)
        {
            return pretended;
        }
#endif
        try
        {
            // WebView.CurrentWebViewPackage exists from Android 8 (API 26); the lowest Android of the app is 10.
            return Android.Webkit.WebView.CurrentWebViewPackage?.VersionName;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    public static WebViewState State() => WebViewRules.Check(InstalledVersion());
}
