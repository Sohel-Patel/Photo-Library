using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace PhotoLibrary.Server.Tests;

/// <summary>
/// The pretend server has no real connections, so a test says from which address a request comes, in place of the network. A request that names no
/// address comes from this computer (as a browser on the server PC). Everything after that is the real server.
/// </summary>
internal sealed class FromAddress : IStartupFilter
{
    public const string Header = "X-Test-From";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextStep) =>
        {
            context.Connection.RemoteIpAddress =
                context.Request.Headers.TryGetValue(Header, out var from) ? IPAddress.Parse(from.ToString())
                : context.Connection.RemoteIpAddress ?? IPAddress.Loopback;
            await nextStep(context);
        });
        next(app);
    };
}
