using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Server.Assets;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Api;

/// <summary>
/// The signed file links: <c>GET /api/v1/files/{id}/small|preview|original?u=&amp;v=&amp;exp=&amp;sig=</c>.
/// No access token: the link itself is the proof (an img or video tag cannot send a token).
/// </summary>
internal static class FileEndpoints
{
    public static void Map(RouteGroupBuilder files)
    {
        files.MapGet("/{id:guid}/{kind}", GetFileAsync);
    }

    private const string BadLinkMessage = "This link is wrong or has expired. Load the list again to get new links.";

    /// <summary>
    /// 200 with the file (thumbnail or original; originals support Range requests).
    /// 403 if the signature is missing, wrong or expired. 404 if the kind is unknown, or the asset does not exist,
    /// is not the link owner's, or has no such file.
    /// </summary>
    private static async Task<Results<PhysicalFileHttpResult, NotFound, ProblemHttpResult>> GetFileAsync(
        Guid id,
        string kind,
        string? u,
        string? v,
        string? exp,
        string? sig,
        SigningKey signingKey,
        AccountGate gate,
        TimeProvider time,
        AssetFileService files,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!FileUrlService.TryParseKind(kind, out var fileKind))
        {
            return TypedResults.NotFound();
        }

        // 1. The signature, before anything else: a wrong link never reaches the database or the disk.
        //    Thumbnails need their version; for originals the version is always 0.
        var version = 0;
        if (!Guid.TryParseExact(u, "N", out var ownerId)
            || !long.TryParse(exp, NumberStyles.None, CultureInfo.InvariantCulture, out var expiresAtUnix)
            || (fileKind != FileUrlKind.Original && !int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out version)))
        {
            return BadLink();
        }

        // The account of the link must be on, a member, and the link must have been made after its latest sign-out
        // (task 4.6d). The sign-out epoch is part of the signature: an older link no longer matches. The same words
        // for every refusal, so nobody learns which accounts exist or are off.
        var owner = await gate.GetForLinkAsync(ownerId, cancellationToken);
        if (owner is null)
        {
            return BadLink();
        }

        var claim = new FileUrlClaim(fileKind, id, ownerId, version, expiresAtUnix, owner.Epoch);
        var now = time.GetUtcNow();
        if (!FileUrlSigner.IsValid(signingKey.FileUrlKey, claim, sig, now))
        {
            return BadLink();
        }

        // 2. The owner check, the same as for the token endpoints: the asset must belong to the user in the link.
        if (fileKind == FileUrlKind.Original)
        {
            var original = await files.FindOriginalAsync(ownerId, id, cancellationToken);
            if (original is null)
            {
                return TypedResults.NotFound();
            }

            return TypedResults.PhysicalFile(
                original.FullPath,
                original.MimeType,
                fileDownloadName: original.FileName,
                enableRangeProcessing: true);
        }

        var size = fileKind == FileUrlKind.Small ? ThumbnailSize.Small : ThumbnailSize.Preview;
        var path = await files.FindThumbnailAsync(ownerId, id, size, cancellationToken);
        if (path is null)
        {
            return TypedResults.NotFound();
        }

        // The browser may keep it until the link expires. After that, the link is never asked for again
        // (the list gives a new one), so keeping it longer would only fill the cache. "immutable": this link
        // always gives the same picture, because a new thumbnail gets a new version and so a new link.
        // Only on success: a 403 or 404 must not be kept.
        var secondsLeft = expiresAtUnix - now.ToUnixTimeSeconds();
        response.Headers.CacheControl = $"private, max-age={secondsLeft.ToString(CultureInfo.InvariantCulture)}, immutable";
        return TypedResults.PhysicalFile(path, "image/webp");
    }

    private static ProblemHttpResult BadLink() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, detail: BadLinkMessage);
}
