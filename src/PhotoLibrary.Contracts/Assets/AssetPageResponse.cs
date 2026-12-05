namespace PhotoLibrary.Contracts.Assets;

/// <summary>What the grid needs to know about one photo or video.</summary>
/// <param name="Type">"Photo" or "Video".</param>
/// <param name="Width">Upright width in pixels; null until the thumbnails are made.</param>
/// <param name="Height">Upright height in pixels; null until the thumbnails are made.</param>
/// <param name="TakenAtUtc">When it was taken, in UTC (sent with a "Z" at the end).</param>
/// <param name="TakenAtLocal">The clock time where it was taken (no time zone). Show this one to people.</param>
/// <param name="ThumbStatus">"Pending" (not made yet), "Ready" or "Failed". Ask for a thumbnail only when Ready.</param>
/// <param name="Urls">Signed links to the files. They work without a token, so they can go straight into img and video tags.</param>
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
    bool IsFavorite,
    AssetUrls Urls);

/// <summary>
/// Signed links to one asset's files, relative to the server (for example "/api/v1/files/..."). Add the server
/// address in front when the app runs somewhere else (the phone). A link works for this asset and this file only,
/// and stops working after a while: then load the list again to get new links.
/// </summary>
/// <param name="Small">The small thumbnail for the grid. Null unless ThumbStatus is "Ready".</param>
/// <param name="Preview">The big thumbnail for the viewer. Null unless ThumbStatus is "Ready".</param>
/// <param name="Original">The original file, exactly as uploaded (supports Range requests, so videos can play).</param>
public sealed record AssetUrls(string? Small, string? Preview, string Original);

/// <summary>
/// Answer of <c>GET /api/v1/assets?month=yyyy-MM&amp;cursor=</c>: one page of a month's photos, newest first.
/// </summary>
/// <param name="NextCursor">
/// Send this as <c>cursor</c> to get the next page. Null when this was the last page of the month.
/// </param>
public sealed record AssetPageResponse(IReadOnlyList<AssetSummary> Items, string? NextCursor);
