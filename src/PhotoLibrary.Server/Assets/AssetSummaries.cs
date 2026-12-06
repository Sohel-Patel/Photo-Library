using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Assets;

/// <summary>Turns a database row into the <see cref="AssetSummary"/> the clients get (timeline and trash).</summary>
internal static class AssetSummaries
{
    public static AssetSummary ToSummary(this Asset a, FileUrlService fileUrls) => new(
        a.Id,
        a.Type.ToString(),
        a.MimeType,
        a.OriginalFileName,
        a.SizeBytes,
        a.Width,
        a.Height,
        a.DurationSeconds,
        // SQLite does not remember that this is UTC. Mark it, so the JSON gets a "Z" at the end.
        DateTime.SpecifyKind(a.TakenAtUtc, DateTimeKind.Utc),
        a.TakenAtLocal,
        a.ThumbStatus.ToString(),
        a.IsFavorite,
        fileUrls.ForAsset(a.Id, a.OwnerId, a.ThumbStatus, a.ThumbVersion));
}
