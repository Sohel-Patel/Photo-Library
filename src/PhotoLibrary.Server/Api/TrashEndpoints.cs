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
        trash.MapDelete("/{id:guid}", DeleteForeverAsync);
        trash.MapPost("/empty", EmptyAsync);
    }

    /// <summary>
    /// Delete forever: 204 when the item is marked (and, normally, already completely gone).
    /// 404 if the user has no such item IN THE TRASH: a photo in the timeline is never deleted forever by this.
    /// </summary>
    private static async Task<Results<NoContent, NotFound>> DeleteForeverAsync(
        Guid id, ClaimsPrincipal user, TrashPurger purger, CancellationToken cancellationToken)
    {
        if (!await purger.MarkOneAsync(UserId(user), id, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        // The note is saved. If a file is in use now, the background pass finishes it later; for the user it is gone.
        await purger.TryFinishNowAsync(id, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Empty trash: 202 with the number of items. They are marked at once (one database UPDATE) and the background
    /// pass deletes their files: thousands of files can take a while on a slow disk, and the page need not wait.
    /// </summary>
    private static async Task<Accepted<EmptyTrashResponse>> EmptyAsync(
        ClaimsPrincipal user, TrashPurger purger, TrashSignal signal, CancellationToken cancellationToken)
    {
        var count = await purger.MarkAllAsync(UserId(user), cancellationToken);
        signal.Notify();
        return TypedResults.Accepted((string?)null, new EmptyTrashResponse(count));
    }

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!);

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

        var page = await trashService.GetPageAsync(UserId(user), pageCursor, options.Value.AssetPageSize, cancellationToken);
        return TypedResults.Ok(page);
    }
}
