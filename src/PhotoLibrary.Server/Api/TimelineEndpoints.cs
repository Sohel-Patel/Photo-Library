using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Timeline;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server.Assets;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Api;

internal static class TimelineEndpoints
{
    public static void Map(RouteGroupBuilder timeline)
    {
        timeline.MapGet("/buckets", GetBucketsAsync); // needs a valid access token (the group rule)
    }

    /// <summary>200 with the number of photos per month of the logged-in user, newest month first, and how many items one change may have.</summary>
    private static async Task<Ok<TimelineBucketsResponse>> GetBucketsAsync(
        ClaimsPrincipal user,
        TimelineService timeline,
        IOptions<PhotoLibraryOptions> options,
        CancellationToken cancellationToken)
    {
        var ownerId = Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!);
        var buckets = await timeline.GetBucketsAsync(ownerId, cancellationToken);
        return TypedResults.Ok(new TimelineBucketsResponse(buckets) { MaxAssetsPerChange = options.Value.MaxAssetsPerChange });
    }
}
