using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server.Assets;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Api;

internal static class AssetEndpoints
{
    public static void Map(RouteGroupBuilder assets)
    {
        // All need a valid access token (the group rule).
        assets.MapGet("", ListAsync);
        assets.MapPost("/check", CheckAsync);
    }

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

        var ownerId = Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!);
        var page = await timeline.GetPageAsync(ownerId, timelineMonth, pageCursor, options.Value.AssetPageSize, cancellationToken);
        return TypedResults.Ok(page);
    }

    /// <summary>
    /// 200 with the hashes the server does not have yet.
    /// 400 if the list is empty, too long, or has a hash that is not 64 hex characters.
    /// </summary>
    private static async Task<Results<Ok<AssetCheckResponse>, ValidationProblem>> CheckAsync(
        AssetCheckRequest request,
        ClaimsPrincipal user,
        AssetCheckService checker,
        IOptions<PhotoLibraryOptions> options,
        CancellationToken cancellationToken)
    {
        var maxHashes = options.Value.MaxHashesPerCheck;

        if (request.Hashes.Count == 0)
        {
            return HashesError("Send at least one hash.");
        }

        if (request.Hashes.Count > maxHashes)
        {
            return HashesError($"Send at most {maxHashes} hashes at a time, not {request.Hashes.Count}.");
        }

        // Lower case, and each hash only once. A HashSet remembers which ones we have seen.
        var hashes = new List<string>();
        var seen = new HashSet<string>();
        foreach (var value in request.Hashes)
        {
            if (!Sha256Hash.TryNormalize(value, out var hash))
            {
                return HashesError($"'{value}' is not a SHA-256 hash (64 hex characters).");
            }
            if (seen.Add(hash))
            {
                hashes.Add(hash);
            }
        }

        var ownerId = Guid.Parse(user.FindFirstValue(AuthClaims.UserId)!);
        var missing = await checker.FindMissingAsync(ownerId, hashes, cancellationToken);
        return TypedResults.Ok(new AssetCheckResponse(missing));
    }

    private static ValidationProblem HashesError(string message) => Error("hashes", message);

    /// <summary>A 400 answer that says which field is wrong and why.</summary>
    private static ValidationProblem Error(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
