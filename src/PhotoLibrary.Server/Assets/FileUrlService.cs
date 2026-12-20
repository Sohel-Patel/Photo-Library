using System.Globalization;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Assets;

/// <summary>
/// Builds the signed links to an asset's files, for example
/// <c>/api/v1/files/3f2a.../small?u=9c1b...&amp;v=2&amp;exp=1765000000&amp;sig=...</c>.
/// </summary>
/// <remarks>
/// u = the owner, v = the thumbnail version (thumbnails only), exp = when the link stops working,
/// sig = the signature over all of these plus the asset id and the kind (see <see cref="FileUrlSigner"/>).
/// </remarks>
public sealed class FileUrlService(SigningKey signingKey, TimeProvider time, IOptions<AuthOptions> options, AccountGate gate)
{
    /// <summary>Where the signed file endpoints live.</summary>
    public const string BasePath = "/api/v1/files";

    /// <summary>The three links of one asset. Thumbnail links only when the thumbnails are Ready.</summary>
    public AssetUrls ForAsset(Guid assetId, Guid ownerId, ThumbStatus thumbStatus, int thumbVersion)
    {
        var now = time.GetUtcNow();
        var thumbnailExpiry = FileUrlSigner.ExpiryFor(now, TimeSpan.FromHours(options.Value.ThumbnailUrlHours));
        var originalExpiry = FileUrlSigner.ExpiryFor(now, TimeSpan.FromHours(options.Value.OriginalUrlHours));
        var epoch = gate.EpochOfCached(ownerId); // the owner just asked with a token, so the gate knows the account (task 4.6d)

        string? Thumbnail(FileUrlKind kind) =>
            thumbStatus == ThumbStatus.Ready
                ? Build(new FileUrlClaim(kind, assetId, ownerId, thumbVersion, thumbnailExpiry, epoch))
                : null;

        return new AssetUrls(
            Small: Thumbnail(FileUrlKind.Small),
            Preview: Thumbnail(FileUrlKind.Preview),
            Original: Build(new FileUrlClaim(FileUrlKind.Original, assetId, ownerId, Version: 0, originalExpiry, epoch)));
    }

    /// <summary>The link for one claim, signed with the server's file link key.</summary>
    public string Build(FileUrlClaim claim)
    {
        var signature = FileUrlSigner.Sign(signingKey.FileUrlKey, claim);
        var version = claim.Kind == FileUrlKind.Original ? "" : $"&v={claim.Version}";

        // Ids as 32 hex characters, numbers without separators, and a URL-safe signature:
        // nothing in the link needs escaping.
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{BasePath}/{claim.AssetId:N}/{PathSegment(claim.Kind)}?u={claim.OwnerId:N}{version}&exp={claim.ExpiresAtUnix}&sig={signature}");
    }

    /// <summary>Reads the kind from the path ("small", "preview" or "original"). False for anything else.</summary>
    public static bool TryParseKind(string? segment, out FileUrlKind kind)
    {
        foreach (var candidate in Enum.GetValues<FileUrlKind>())
        {
            if (PathSegment(candidate) == segment)
            {
                kind = candidate;
                return true;
            }
        }

        kind = default;
        return false;
    }

    /// <summary>"small", "preview" or "original": the part of the path that says which file.</summary>
    public static string PathSegment(FileUrlKind kind) => kind switch
    {
        FileUrlKind.Small => "small",
        FileUrlKind.Preview => "preview",
        FileUrlKind.Original => "original",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
