using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Api;

internal static class ServerEndpoints
{
    public static void Map(RouteGroupBuilder server)
    {
        // No login: the apps ask this first, also before setup (when nobody can log in yet).
        server.MapGet("/info", GetInfoAsync).AllowAnonymous();
    }

    /// <summary>200 with the name, the version and whether setup is done. Nothing private: no user names, no paths.</summary>
    private static async Task<Ok<ServerInfoResponse>> GetInfoAsync(UserManager<AppUser> users, CancellationToken cancellationToken)
    {
        // The same rule as setup: setup is done as soon as any account exists.
        var setupDone = await users.Users.AnyAsync(cancellationToken);
        return TypedResults.Ok(new ServerInfoResponse(AppVersion.ProductName, AppVersion.Short, setupDone));
    }
}
