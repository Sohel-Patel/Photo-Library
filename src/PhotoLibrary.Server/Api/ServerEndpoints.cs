using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Uploads;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Settings;
using PhotoLibrary.Server.Uploads;

namespace PhotoLibrary.Server.Api;

internal static class ServerEndpoints
{
    public static void Map(RouteGroupBuilder server)
    {
        // No login: the apps ask this first, also before setup (when nobody can log in yet).
        server.MapGet("/info", GetInfoAsync).AllowAnonymous();

        // A member only (the admin has no library): it tells THIS member what they may upload now.
        server.MapGet("/status", GetStatusAsync).RequireAuthorization(AccessPolicies.MemberOnly);
    }

    private const long BytesPerMb = 1024L * 1024;

    /// <summary>
    /// 200 with the room this user has for uploads now (the smallest of the disk, the server limit and the user's
    /// quota), whether uploads are accepted, and the upload limits. No paths, nothing about other users.
    /// </summary>
    private static async Task<Ok<ServerStatusResponse>> GetStatusAsync(
        ClaimsPrincipal user,
        UploadLimitService limits,
        IOptions<PhotoLibraryOptions> options,
        CancellationToken cancellationToken)
    {
        var ownerId = Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!);

        // Asking with a 1-byte file gives the answer to "would the server take anything at all now?",
        // with the same words it uses when it refuses a real upload.
        var input = await limits.ReadNumbersAsync(ownerId, fileSizeBytes: 1, cancellationToken);
        var accepted = UploadLimits.IsAllowed(input, out var reason);
        var room = UploadLimits.Room(input);

        return TypedResults.Ok(new ServerStatusResponse(
            RoomBytes: room.Bytes,
            LimitedBy: room.LimitedBy.ToString(),
            UploadsAccepted: accepted,
            Reason: accepted ? null : reason,
            UserUsedBytes: input.UserUsedBytes,
            UserQuotaBytes: input.UserQuotaBytes,
            MaxUploadSizeBytes: options.Value.MaxUploadSizeMb * BytesPerMb,
            MaxHashesPerCheck: options.Value.MaxHashesPerCheck,
            AcceptedMimeTypes: [.. MediaTypeDetector.Supported.Select(t => t.MimeType).Distinct()]));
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
