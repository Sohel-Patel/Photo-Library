using System.Net;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Networking;

/// <summary>
/// The admin's switch "Only encrypted connections for phones" (task 5.4g). Off by default; nothing but the admin's own click turns it on, so an
/// update never does. It is kept in the library's database and, for the question on every request, in memory.
/// </summary>
public sealed class EncryptedOnlySwitch
{
    private volatile bool _isOn;

    public bool IsOn
    {
        get => _isOn;
        set => _isOn = value;
    }
}

/// <summary>Reads the switch once at start, before the server takes requests.</summary>
internal sealed class EncryptedOnlyHostedService(IServiceScopeFactory scopeFactory, EncryptedOnlySwitch encryptedOnly) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        encryptedOnly.IsOn = await scope.ServiceProvider.GetRequiredService<ServerSettingsService>().GetEncryptedOnlyAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>What the server does with a request while the switch is on.</summary>
public static class EncryptedOnlyRule
{
    /// <summary>
    /// The words an app gets. An old app shows them as they are, so they say what to do. The second sentence is for an updated app that never saved
    /// this server's key: only a QR code can bring it the key.
    /// </summary>
    public const string UpdateTheApp =
        "This server accepts only encrypted connections. Update the PhotoLibrary app. If it is already new, connect this phone again with a QR code.";

    /// <summary>
    /// 503 and not 401 or another 4xx, because of the apps that are already on the phones (0.4.1 and 0.5.0): 401 would delete their login, and a
    /// 4xx would make their backup mark photos as "not accepted". With 503 they wait, keep everything and go on after the update.
    /// </summary>
    public const int RefusedStatus = StatusCodes.Status503ServiceUnavailable;

    /// <summary>"Who are you?" and "prove it" carry nothing private, and a phone needs them to find the encrypted port.</summary>
    private static readonly string[] AlwaysOpen = ["/api/v1/server/info", "/api/v1/server/prove"];

    /// <summary>
    /// Does this connection come from the server PC itself? Decided by the address of the connection and by nothing else: everybody can write
    /// "localhost" into the Host header. An unknown address is not this computer.
    /// </summary>
    public static bool IsFromThisComputer(IPAddress? remote) =>
        remote is not null && IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);

    public static WebApplication UseEncryptedOnly(this WebApplication app)
    {
        var encryptedOnly = app.Services.GetRequiredService<EncryptedOnlySwitch>();
        app.Use(async (context, next) =>
        {
            if (!encryptedOnly.IsOn || IsFromThisComputer(context.Connection.RemoteIpAddress))
            {
                await next(context);
                return;
            }

            if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                if (context.Request.IsHttps || AlwaysOpen.Any(path => context.Request.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                {
                    await next(context);
                    return;
                }

                await TypedResults.Problem(statusCode: RefusedStatus, title: UpdateTheApp).ExecuteAsync(context);
                return;
            }

            // The web page on another computer or phone (question H3 of plan 5.4): not while the switch is on, on neither port.
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = WebApp.WebAppSetup.NoCache;
            await context.Response.WriteAsync(WebPageElsewhere(app.Services.GetRequiredService<PhoneAddressService>().Get().Port), context.RequestAborted);
        });
        return app;
    }

    private static string WebPageElsewhere(int port) =>
        $"""
        <!DOCTYPE html>
        <html lang="en">
        <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>PhotoLibrary</title></head>
        <body>
        <h1>This page opens only on the server PC</h1>
        <p>This PhotoLibrary server accepts only encrypted connections.</p>
        <p>On a phone: open the PhotoLibrary app. To connect a phone, tap "Scan QR code" in the app.</p>
        <p>On the server PC: open http://localhost:{port}</p>
        </body>
        </html>
        """;
}

/// <summary>Tells the code that saves "last seen" whether this request came over an encrypted connection.</summary>
public sealed class RequestConnection(IHttpContextAccessor http)
{
    /// <summary><paramref name="now"/> when the request is encrypted, else null: the value for <c>Device.LastEncryptedUtc</c> of a new login.</summary>
    public DateTime? EncryptedAt(DateTime now) => http.HttpContext?.Request.IsHttps == true ? now : null;
}
