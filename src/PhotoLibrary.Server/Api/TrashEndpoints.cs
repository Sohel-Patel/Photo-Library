using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Trash;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Trash;

namespace PhotoLibrary.Server.Api;

/// <summary>
/// The trash of the logged-in user. Moving to the trash and restoring are under <c>/assets/{id}</c>
/// (see <see cref="AssetEndpoints"/>).
/// </summary>
internal static class TrashEndpoints
{
    public static void Map(RouteGroupBuilder trash)
    {
        // All need a valid access token (the group rule).
        trash.MapGet("", ListAsync);
    }

    /// <summary>
    /// 200 with one page of the user's trash (the item moved there last first), the total count and the trash days.
    /// 400 if the cursor is not one the server made.
    /// </summary>
    private static async Task<Results<Ok<TrashPageResponse>, ValidationProblem>> ListAsync(
        string? cursor,
        ClaimsPrincipal user,
        TrashService trashService,
        IOptions<PhotoLibraryOptions> options,
        CancellationToken cancellationToken)
    {
        AssetPageCursor? pageCursor = null;
        if (!string.IsNullOrEmpty(cursor) && !AssetPageCursor.TryParse(cursor, out pageCursor))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["cursor"] = ["This cursor is not valid. Send the nextCursor of the page before, or no cursor for the first page."],
            });
        }

        var ownerId = Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!);
        var page = await trashService.GetPageAsync(ownerId, pageCursor, options.Value.AssetPageSize, cancellationToken);
        return TypedResults.Ok(page);
    }
}
