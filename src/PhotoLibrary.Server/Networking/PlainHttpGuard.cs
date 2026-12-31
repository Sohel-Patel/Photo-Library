using System.Net;
using System.Text.Encodings.Web;
using PhotoLibrary.Server.Setup;

namespace PhotoLibrary.Server.Networking;

/// <summary>
/// HTTPS only (task 5.4). From another computer or phone, plain HTTP gets NOTHING private: only the two questions of <see cref="AllowedFromTheNetwork"/>
/// and a simple help page. Everything else is refused here, before anything reads the body, so every new endpoint is refused by default. There is no
/// switch and no setting that opens plain HTTP again, also when encrypted connections cannot run.
/// <para>A request from the server PC itself (<c>http://localhost</c>) and every encrypted request go on as before.</para>
/// </summary>
public static class PlainHttpGuard
{
    /// <summary>
    /// The ONLY requests that plain HTTP answers from the network: "who are you, and where is your encrypted port?" and "prove that you are
    /// the server I know" (task 4.9, asked by a phone that looks for a moved server before it moved to HTTPS). Neither carries anything private.
    /// Adding a line here opens it to everybody on the Wi-Fi.
    /// </summary>
    public static readonly IReadOnlyList<(string Method, string Path)> AllowedFromTheNetwork =
    [
        ("GET", "/api/v1/server/info"),
        ("POST", "/api/v1/server/prove"),
    ];

    /// <summary>
    /// 503 and not 401 or another 4xx, because of the apps that are already on the phones (0.4.1 and 0.5.0): 401 would delete their login, and a
    /// 4xx would make their backup mark photos as "not accepted". With 503 they wait, keep everything and go on after the update.
    /// </summary>
    public const int RefusedStatus = StatusCodes.Status503ServiceUnavailable;

    /// <summary>The words an app gets. An old app shows them as they are, so they say what to do.</summary>
    public static string UpdateTheApp(int port) =>
        "Update the app: this server accepts only encrypted connections. If the app is already the newest, "
        + $"open http://localhost:{port} on the server PC.";

    /// <summary>
    /// Does this connection come from the server PC itself? Decided by the address of the connection and by nothing else: everybody can write
    /// "localhost" into the Host header. An unknown address is not this computer.
    /// </summary>
    public static bool IsFromThisComputer(IPAddress? remote) =>
        remote is not null && IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);

    /// <summary>A plain HTTP request that did not come from the server PC: the one kind that this class holds back.</summary>
    public static bool IsPlainFromTheNetwork(HttpContext context)
    {
        if (context.Request.IsHttps)
        {
            return false;
        }

#if DEBUG
        // Debug builds only, for the visual checks: their phone reaches the server through a go-between on this computer. It can only make the
        // server refuse MORE, and a Release server does not know the setting. The check's own calls from the PC say so with a header; the
        // address of their connection is still looked at.
        if (context.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("PretendConnectionsAreFromTheNetwork")
            && !context.Request.Headers.ContainsKey("X-Check-On-The-Server-PC"))
        {
            return true;
        }
#endif
        return !IsFromThisComputer(context.Connection.RemoteIpAddress);
    }

    public static WebApplication UsePlainHttpGuard(this WebApplication app, ServerMode mode)
    {
        var hasKey = mode is { IsSetupMode: false, IsLibraryNotFound: false };
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (!IsPlainFromTheNetwork(context)
                || AllowedFromTheNetwork.Any(allowed => HttpMethods.Equals(request.Method, allowed.Method)
                    && request.Path.Equals(allowed.Path, StringComparison.OrdinalIgnoreCase)))
            {
                await next(context);
                return;
            }

            var port = app.Services.GetRequiredService<PhoneAddressService>().Get().Port;
            var isPage = (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
                && !request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase);
            if (!isPage)
            {
                await TypedResults.Problem(statusCode: RefusedStatus, title: UpdateTheApp(port)).ExecuteAsync(context);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = WebApp.WebAppSetup.NoCache;
            var https = hasKey ? app.Services.GetService<HttpsEndpoint>()?.Port : null;
            await context.Response.WriteAsync(
                HelpPage(context.Connection.LocalIpAddress, https, port, hasKey), context.RequestAborted);
        });
        return app;
    }

    private const string HelpPageStyle =
        "body{font-family:system-ui,sans-serif;max-width:34rem;margin:0 auto;padding:1rem;line-height:1.5;overflow-wrap:anywhere}";

    /// <summary>
    /// The only page that plain HTTP shows to the network. It holds no script and nothing private. The secure address is made from the address
    /// that the request ARRIVED at, never from the Host header.
    /// </summary>
    public static string HelpPage(IPAddress? arrivedAt, int? httpsPort, int httpPort, bool setupDone)
    {
        var address = arrivedAt is null ? null : arrivedAt.IsIPv4MappedToIPv6 ? arrivedAt.MapToIPv4() : arrivedAt;
        var host = address is null ? "your-server-address"
            : address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{address}]"
            : address.ToString();
        var encoded = HtmlEncoder.Default.Encode(host);
        var browser = !setupDone
            ? $"<p>This server is not ready yet. Go to the server PC and open http://localhost:{httpPort} there.</p>"
            : httpsPort is not { } secure
                ? $"<p>A browser on this device cannot open this server now. Go to the server PC and open http://localhost:{httpPort} there to see why.</p>"
                : $"""
                   <p>Open this address: <a href="https://{encoded}:{secure}/">https://{encoded}:{secure}</a></p>
                   <p><strong>Your browser will show a warning</strong> that the connection is not private. This is because your server makes its own
                   security certificate, and no company has checked it. The connection is still encrypted.</p>
                   <p>Go on <strong>only at home, on your own Wi-Fi</strong>: choose "Advanced", then "Continue" or "Proceed".</p>
                   """;
        return $"""
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>PhotoLibrary</title>
            <style>{HelpPageStyle}</style></head>
            <body>
            <h1>This address is not encrypted</h1>
            <p>Nothing private is sent here, so this page cannot show your photos.</p>
            <h2>On a phone</h2>
            <p>Use the PhotoLibrary app, in its newest version.</p>
            <p>To connect a new phone: install the app, tap "Scan QR code" in the app, and scan the code with the app, not with the camera.</p>
            <h2>In a web browser</h2>
            {browser}
            <p>On the server PC itself, open http://localhost:{httpPort}. There is no warning there.</p>
            </body>
            </html>
            """;
    }
}

/// <summary>Tells the code that saves "last seen" whether this request came over an encrypted connection.</summary>
public sealed class RequestConnection(IHttpContextAccessor http)
{
    /// <summary><paramref name="now"/> when the request is encrypted, else null: the value for <c>Device.LastEncryptedUtc</c> of a new login.</summary>
    public DateTime? EncryptedAt(DateTime now) => http.HttpContext?.Request.IsHttps == true ? now : null;
}
