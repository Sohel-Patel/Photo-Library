using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Trash;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Server.Assets;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Trash;

namespace PhotoLibrary.Server.Api;

internal static class AssetEndpoints
{
    public static void Map(RouteGroupBuilder assets)
    {
        // All need a valid access token (the group rule).
        assets.MapGet("", ListAsync);
        assets.MapPost("/check", CheckAsync);
        assets.MapPost("/deleted/forget", ForgetAsync);
        assets.MapGet("/{id:guid}/thumbnail", ThumbnailAsync);
        assets.MapGet("/{id:guid}/original", OriginalAsync);
        assets.MapDelete("/{id:guid}", MoveToTrashAsync);
        assets.MapPost("/{id:guid}/restore", RestoreAsync);
        assets.MapPost("/trash", MoveManyToTrashAsync);
        assets.MapPost("/restore", RestoreManyAsync);
    }

    /// <summary>
    /// 204: the item is in the trash now (also when it was there already). Nothing is deleted from the disk.
    /// 404 if the item is not the user's.
    /// </summary>
    private static async Task<Results<NoContent, NotFound>> MoveToTrashAsync(
        Guid id, ClaimsPrincipal user, TrashService trash, CancellationToken cancellationToken) =>
        await trash.MoveToTrashAsync(UserId(user), id, cancellationToken)
            ? TypedResults.NoContent()
            : TypedResults.NotFound();

    /// <summary>
    /// 204: the item is back in the timeline (also when it was not in the trash). 404 if it is not the user's.
    /// 409 if deleting it forever has begun, or its file is gone.
    /// </summary>
    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> RestoreAsync(
        Guid id, ClaimsPrincipal user, TrashService trash, CancellationToken cancellationToken)
    {
        var result = await trash.RestoreAsync(UserId(user), id, cancellationToken);
        return result switch
        {
            RestoreResult.Restored => TypedResults.NoContent(),
            RestoreResult.NotFound => TypedResults.NotFound(),
            RestoreResult.DeletingForever => Conflict("This item is being deleted forever. It cannot be restored."),
            RestoreResult.FileMissing => Conflict("The file of this item is gone, so it cannot be restored."),
            _ => throw new InvalidOperationException($"Unknown restore result {result}."),
        };
    }

    /// <summary>
    /// 200 with two lists: what is in the trash now, and what the user does not have (task 5.1). All items are moved in one step.
    /// 400 if the list is empty or longer than <c>MaxAssetsPerChange</c>; then nothing changes.
    /// </summary>
    private static async Task<Results<Ok<TrashManyResponse>, ValidationProblem>> MoveManyToTrashAsync(
        AssetIdsRequest request,
        ClaimsPrincipal user,
        TrashService trash,
        IOptions<PhotoLibraryOptions> options,
        CancellationToken cancellationToken)
    {
        var ids = ReadIds(request.Ids, options.Value.MaxAssetsPerChange, out var error);
        return ids is null
            ? error!
            : TypedResults.Ok(await trash.MoveManyToTrashAsync(UserId(user), ids, cancellationToken));
    }

    /// <summary>
    /// 200 with two lists: what is in the timeline now, and what could not come back and why (task 5.1).
    /// 400 like <see cref="MoveManyToTrashAsync"/>.
    /// </summary>
    private static async Task<Results<Ok<RestoreManyResponse>, ValidationProblem>> RestoreManyAsync(
        AssetIdsRequest request,
        ClaimsPrincipal user,
        TrashService trash,
        IOptions<PhotoLibraryOptions> options,
        CancellationToken cancellationToken)
    {
        var ids = ReadIds(request.Ids, options.Value.MaxAssetsPerChange, out var error);
        return ids is null
            ? error!
            : TypedResults.Ok(await trash.RestoreManyAsync(UserId(user), ids, cancellationToken));
    }

    /// <summary>The rules for a list of item ids: 1 to <paramref name="max"/>, each counted once. Else null and a 400 answer.</summary>
    private static List<Guid>? ReadIds(List<Guid> sent, int max, out ValidationProblem? error)
    {
        var ids = sent.Distinct().ToList(); // keeps the order
        error = ids.Count == 0 ? Error("ids", "Send at least one item.")
            : ids.Count > max ? Error("ids", $"Send at most {max} items at a time, not {ids.Count}.")
            : null;
        return error is null ? ids : null;
    }

    private static ProblemHttpResult Conflict(string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: title);

    /// <summary>
    /// A thumbnail never changes for the same asset id, so the browser may keep it for a year without asking
    /// again. "private": only the user's own browser may keep it, not a shared proxy.
    /// </summary>
    private const string ThumbnailCacheControl = "private, max-age=31536000, immutable";

    /// <summary>
    /// 200 with the WebP thumbnail: <c>size=small</c> (the default, for the grid) or <c>size=preview</c> (for the viewer).
    /// 404 if the asset is not the user's, or has no thumbnail yet. 400 for an unknown size.
    /// </summary>
    private static async Task<Results<PhysicalFileHttpResult, NotFound, ValidationProblem>> ThumbnailAsync(
        Guid id,
        string? size,
        ClaimsPrincipal user,
        AssetFileService files,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        ThumbnailSize? thumbnailSize = size?.ToLowerInvariant() switch
        {
            null or "small" => ThumbnailSize.Small,
            "preview" => ThumbnailSize.Preview,
            _ => null,
        };
        if (thumbnailSize is null)
        {
            return Error("size", "Size must be 'small' or 'preview'.");
        }

        var path = await files.FindThumbnailAsync(UserId(user), id, thumbnailSize.Value, cancellationToken);
        if (path is null)
        {
            return TypedResults.NotFound();
        }

        response.Headers.CacheControl = ThumbnailCacheControl; // only on success: a 404 must not be kept
        return TypedResults.PhysicalFile(path, "image/webp");
    }

    /// <summary>
    /// 200 with the original file, exactly as it was uploaded, with its original file name.
    /// Supports Range requests (206): a video can start playing in the middle, and a broken download can go on.
    /// 404 if the asset is not the user's, or its file is missing.
    /// </summary>
    private static async Task<Results<PhysicalFileHttpResult, NotFound>> OriginalAsync(
        Guid id,
        ClaimsPrincipal user,
        AssetFileService files,
        CancellationToken cancellationToken)
    {
        var original = await files.FindOriginalAsync(UserId(user), id, cancellationToken);
        if (original is null)
        {
            return TypedResults.NotFound();
        }

        // PhysicalFile streams the file from disk (it is never loaded fully into memory) and only reads it.
        return TypedResults.PhysicalFile(
            original.FullPath,
            original.MimeType,
            fileDownloadName: original.FileName,
            enableRangeProcessing: true);
    }

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!);

    /// <summary>
    /// 200 with one page of the logged-in user's photos in <paramref name="month"/>, newest first.
    /// 400 if the month is missing or not like "2026-12", or the cursor is not one the server made.
    /// </summary>
    private static async Task<Results<Ok<AssetPageResponse>, ValidationProblem>> ListAsync(
        string? month,
        string? cursor,
        ClaimsPrincipal user,
        TimelineService timeline,
        IOptions<PhotoLibraryOptions> options,
        CancellationToken cancellationToken)
    {
        if (!TimelineMonth.TryParse(month, out var timelineMonth))
        {
            return Error("month", "Give the month as yyyy-MM, for example ?month=2026-12.");
        }

        AssetPageCursor? pageCursor = null;
        if (!string.IsNullOrEmpty(cursor) && !AssetPageCursor.TryParse(cursor, out pageCursor))
        {
            return Error("cursor", "This cursor is not valid. Send the nextCursor of the page before, or no cursor for the first page.");
        }

        var ownerId = UserId(user);
        var page =await timeline.GetPageAsync(ownerId, timelineMonth, pageCursor, options.Value.AssetPageSize, cancellationToken);
        return TypedResults.Ok(page);
    }

    /// <summary>
    /// 200 with the hashes the server does not have yet (<c>missing</c>) and the ones the user deleted forever
    /// (<c>deletedOnServer</c>, not to be uploaded).
    /// 400 if the list is empty, too long, or has a hash that is not 64 hex characters.
    /// </summary>
    private static async Task<Results<Ok<AssetCheckResponse>, ValidationProblem>> CheckAsync(
        AssetCheckRequest request,
        ClaimsPrincipal user,
        AssetCheckService checker,
        IOptions<PhotoLibraryOptions> options,
        CancellationToken cancellationToken)
    {
        var hashes = ReadHashes(request.Hashes, options.Value.MaxHashesPerCheck, out var error);
        if (hashes is null)
        {
            return error!;
        }

        var ownerId = UserId(user);
        var result = await checker.CheckAsync(ownerId, hashes, cancellationToken);
        return TypedResults.Ok(new AssetCheckResponse(result.Missing) { DeletedOnServer = result.DeletedOnServer });
    }

    /// <summary>
    /// 200 <c>{ "forgotten": n }</c>: the user's remembered fingerprints for these hashes are removed, so the next
    /// backup uploads these photos again (task 3.6b). Only the logged-in user's own are touched; a hash that is not
    /// remembered is not an error, so the call may be sent twice. Same rules for the list as <c>check</c>; else 400.
    /// </summary>
    private static async Task<Results<Ok<AssetForgetResponse>, ValidationProblem>> ForgetAsync(
        AssetForgetRequest request,
        ClaimsPrincipal user,
        AssetCheckService checker,
        IOptions<PhotoLibraryOptions> options,
        CancellationToken cancellationToken)
    {
        var hashes = ReadHashes(request.Hashes, options.Value.MaxHashesPerCheck, out var error);
        if (hashes is null)
        {
            return error!;
        }

        var forgotten = await checker.ForgetAsync(UserId(user), hashes, cancellationToken);
        return TypedResults.Ok(new AssetForgetResponse(forgotten));
    }

    /// <summary>
    /// The rules for a list of hashes (the same for <c>check</c> and <c>forget</c>): 1 to <paramref name="maxHashes"/>,
    /// each 64 hex characters. Gives them in lower case, each once, in the order sent; or null and a 400 answer.
    /// </summary>
    private static List<string>? ReadHashes(List<string> sent, int maxHashes, out ValidationProblem? error)
    {
        error = null;
        if (sent.Count == 0)
        {
            error = HashesError("Send at least one hash.");
            return null;
        }

        if (sent.Count > maxHashes)
        {
            error = HashesError($"Send at most {maxHashes} hashes at a time, not {sent.Count}.");
            return null;
        }

        // Lower case, and each hash only once. A HashSet remembers which ones we have seen.
        var hashes = new List<string>();
        var seen = new HashSet<string>();
        foreach (var value in sent)
        {
            if (!Sha256Hash.TryNormalize(value, out var hash))
            {
                error = HashesError($"'{value}' is not a SHA-256 hash (64 hex characters).");
                return null;
            }
            if (seen.Add(hash))
            {
                hashes.Add(hash);
            }
        }

        return hashes;
    }

    private static ValidationProblem HashesError(string message) => Error("hashes", message);

    /// <summary>A 400 answer that says which field is wrong and why.</summary>
    private static ValidationProblem Error(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
