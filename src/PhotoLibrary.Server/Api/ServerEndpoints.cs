using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Api;

internal static class ServerEndpoints
{
    public static void Map(RouteGroupBuilder server)
    {
        // No login: the apps ask this first, also before setup (when nobody can log in yet).
        server.MapGet("/info", GetInfoAsync).AllowAnonymous();
    }

    /// <summary>
    /// 200 with the name, the version, the server name the owner chose, whether setup is done, and the server's random id.
    /// Nothing private: no user names, no paths. (In setup mode the answer comes from SetupModeEndpoints.)
    /// </summary>
    private static async Task<Ok<ServerInfoResponse>> GetInfoAsync(
        UserManager<AppUser> users, ServerSettingsService settings, CancellationToken cancellationToken)
    {
        // The same rule as setup: setup is done as soon as any account exists.
        var setupDone = await users.Users.AnyAsync(cancellationToken);
        var serverName = await settings.GetServerNameAsync(cancellationToken);
        var serverId = await settings.GetServerIdAsync(cancellationToken); // made at start (ServerIdHostedService)
        return TypedResults.Ok(new ServerInfoResponse(
            AppVersion.ProductName, AppVersion.Short, setupDone, ServerName: serverName, ServerId: serverId));
    }
}
