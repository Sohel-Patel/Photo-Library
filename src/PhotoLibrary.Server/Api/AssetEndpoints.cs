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
        assets.MapPost("/check", CheckAsync); // needs a valid access token (the group rule)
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

    private static ValidationProblem HashesError(string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["hashes"] = [message] });
}
