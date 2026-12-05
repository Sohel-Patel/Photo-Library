namespace PhotoLibrary.Contracts.Assets;

/// <summary>What the grid needs to know about one photo or video.</summary>
/// <param name="Type">"Photo" or "Video".</param>
/// <param name="Width">Upright width in pixels; null until the thumbnails are made.</param>
/// <param name="Height">Upright height in pixels; null until the thumbnails are made.</param>
/// <param name="TakenAtUtc">When it was taken, in UTC (sent with a "Z" at the end).</param>
/// <param name="TakenAtLocal">The clock time where it was taken (no time zone). Show this one to people.</param>
/// <param name="ThumbStatus">"Pending" (not made yet), "Ready" or "Failed". Ask for a thumbnail only when Ready.</param>
public sealed record AssetSummary(
    Guid Id,
    string Type,
    string MimeType,
    string OriginalFileName,
    long SizeBytes,
    int? Width,
    int? Height,
    double? DurationSeconds,
    DateTime TakenAtUtc,
    DateTime TakenAtLocal,
    string ThumbStatus,
    bool IsFavorite);

/// <summary>
/// Answer of <c>GET /api/v1/assets?month=yyyy-MM&amp;cursor=</c>: one page of a month's photos, newest first.
/// </summary>
/// <param name="NextCursor">
/// Send this as <c>cursor</c> to get the next page. Null when this was the last page of the month.
/// </param>
public sealed record AssetPageResponse(IReadOnlyList<AssetSummary> Items, string? NextCursor);
