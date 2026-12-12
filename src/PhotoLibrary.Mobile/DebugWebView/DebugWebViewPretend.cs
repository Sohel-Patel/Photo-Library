#if DEBUG
namespace PhotoLibrary.Mobile.DebugWebView;

// DEBUG BUILDS ONLY. This whole file sits inside one #if DEBUG, and the only place that uses it (WebViewCheck) does too, so a Release app
// has no class, no file name and no code path for it (check 3.5 Part C proves it).
//
// Why it exists: the check phones have a new WebView (133 and 139), so the "update your WebView" message of task 3.8d could never be seen
// there. The phone check writes a version number into the file "webview-pretend.txt" in the app's private folder (adb run-as works on a
// Debug app only) and starts the app: it then reacts as if the installed WebView had that version.

/// <summary>The WebView version the check wants the app to believe in, or null when the file is not there.</summary>
public static class DebugWebViewPretend
{
    public const string FileName = "webview-pretend.txt";

    public static string? VersionFrom(string folder)
    {
        var path = Path.Combine(folder, FileName);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }
}
#endif
