using Android.Util;
using Android.Webkit;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Serves the page's photos and videos through the app (task 3.3b). The page is https://0.0.0.1/ and Android's WebView will not
/// load a picture from the server's plain-http address into it ("mixed content": no WebView setting helps, checked on the
/// phone), so the page asks the app's own address (https://0.0.0.1/api/v1/files/...) and this class fetches the file from the
/// chosen server and streams it back. All rules are in <see cref="FileRequestRules"/> (what is served, what is refused) and
/// <see cref="FileProxy"/> (the request, through the home-network and server-identity chain). This class only joins them to the
/// WebView's event.
/// </summary>
public sealed class AppFileRequests(FileProxy proxy)
{
    private const string LogTag = "PhotoLibrary";
    private static readonly TimeSpan HeadersTimeout = TimeSpan.FromSeconds(30);

    private static readonly Dictionary<string, string> NoHeaders = new() { ["Content-Type"] = "text/plain", ["Content-Length"] = "0" };

    /// <summary>
    /// Runs on a background thread of the WebView, one call per request, so waiting for the server's answer here does not
    /// block the page. Only the answer's headers are waited for; the file itself is streamed while the page reads it.
    /// </summary>
    public void OnWebResourceRequested(object? sender, WebViewWebResourceRequestedEventArgs e)
    {
        switch (FileRequestRules.Decide(e.Method, e.Uri))
        {
            case FileRequestDecision.LeaveToApp:
                return;

            case FileRequestDecision.Refuse:
                e.Handled = true;
                e.SetResponse(403, "Forbidden", NoHeaders, Stream.Null);
                return;
        }

        e.Handled = true;
        try
        {
            var range = e.Headers.FirstOrDefault(h => h.Key.Equals("Range", StringComparison.OrdinalIgnoreCase)).Value;
            using var timeout = new CancellationTokenSource(HeadersTimeout);
            var answer = proxy.GetAsync(FileRequestRules.PathAndQueryForServer(e.Uri), range, timeout.Token).GetAwaiter().GetResult();
            // Not e.SetResponse: its .NET-stream adapter cannot "skip", and the WebView skips to the start of a range by itself (a
            // video jump would read the whole file), and it adds a second Content-Type. So the WebView's own response object is built
            // here, with a stream that skips for free (FileInputStream). Content-Type goes in as the mime type; the length is the stream's.
            answer.Headers.TryGetValue("Content-Type", out var contentType);
            var headers = answer.Headers.Where(h => !h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).ToDictionary(h => h.Key, h => h.Value);
            // InputStreamInvoker: the binding hands the Java stream inside it to the WebView as it is (no second adapter around it).
            var webResponse = new WebResourceResponse(contentType ?? "application/octet-stream", null, answer.StatusCode, answer.Reason, headers,
                new Android.Runtime.InputStreamInvoker(new FileInputStream(answer.Body)));
            e.PlatformArgs!.Response = webResponse;
        }
        catch (Exception exception)
        {
            // A file that cannot be fetched is a broken picture, never a crash of the app.
            Log.Warn(LogTag, $"File request failed: {exception.GetType().Name}: {exception.Message}");
            e.SetResponse(502, "Bad Gateway", NoHeaders, Stream.Null);
        }
    }
}
