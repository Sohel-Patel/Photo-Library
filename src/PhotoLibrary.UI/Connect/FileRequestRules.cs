using System.Text.RegularExpressions;

namespace PhotoLibrary.UI.Connect;

/// <summary>What the phone app does with a request that its page makes.</summary>
public enum FileRequestDecision
{
    /// <summary>Not ours: a file of the app itself (page, scripts, styles) or another address. The app's own handling goes on.</summary>
    LeaveToApp,

    /// <summary>A photo or video file of the chosen server: the app fetches it and hands it to the page (<see cref="FileProxy"/>).</summary>
    ServeFile,

    /// <summary>Asks for something at the app's address that must never be served: it is answered 403, nothing is sent anywhere.</summary>
    Refuse,
}

/// <summary>
/// The rule of "serve the files through the app" (task 3.3b). The page is <c>https://0.0.0.1/</c>; Android's WebView will not
/// load a picture from a plain-http server address into an https page ("mixed content", no setting helps), so the page asks the
/// APP's address for its files (<c>https://0.0.0.1/api/v1/files/...</c>) and the app fetches them from the server.
/// Only <c>GET</c> of <c>/api/v1/files/&lt;id&gt;/small|preview|original</c> is served. Any other path under
/// <c>/api/</c> at the app's address is refused: the page (or a link a server sent) must not be able to make the app call
/// the server's API with it.
/// </summary>
public static partial class FileRequestRules
{
    /// <summary>The address of the app's own page in the WebView.</summary>
    public const string AppHost = "0.0.0.1";

    [GeneratedRegex(@"^/api/v1/files/[0-9a-fA-F]{32}/(small|preview|original)$")]
    private static partial Regex FilePath();

    public static FileRequestDecision Decide(string method, Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals(AppHost, StringComparison.OrdinalIgnoreCase))
        {
            return FileRequestDecision.LeaveToApp;
        }

        // The path as the WebView sent it. Escaped letters ("%2e%2e", "%2F") are not unescaped: a path that is not exactly the
        // file path is refused, so there is nothing to "walk out" of.
        var path = uri.AbsolutePath;
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) && !path.Equals("/api", StringComparison.OrdinalIgnoreCase))
        {
            return FileRequestDecision.LeaveToApp;
        }

        var isRead = method.Equals("GET", StringComparison.OrdinalIgnoreCase); // the server answers GET only
        return isRead && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && FilePath().IsMatch(path)
            ? FileRequestDecision.ServeFile
            : FileRequestDecision.Refuse;
    }

    /// <summary>
    /// The path and query to ask the server for. The query (<c>?u=&amp;v=&amp;exp=&amp;sig=</c>) is kept letter for letter:
    /// the server's signature covers it.
    /// </summary>
    public static string PathAndQueryForServer(Uri uri) => uri.PathAndQuery.TrimStart('/');
}
