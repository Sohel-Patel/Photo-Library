using System.Globalization;
using PhotoLibrary.Contracts.Assets;

namespace PhotoLibrary.UI.Timeline;

/// <summary>How one cell of the grid is drawn.</summary>
public enum AssetCellKind
{
    /// <summary>A photo with a small thumbnail: show the picture.</summary>
    Thumbnail,

    /// <summary>A video without a poster (Pending or Failed): a grey cell with a play icon.</summary>
    Video,

    /// <summary>A video with a poster picture: the picture plus a small play badge in the corner.</summary>
    VideoWithPoster,

    /// <summary>A photo whose thumbnail is not ready (or failed): a plain grey cell.</summary>
    NoThumbnail,
}

/// <summary>Decides how a photo or video is drawn.</summary>
public static class AssetCells
{
    public static AssetCellKind KindOf(AssetSummary asset) =>
        asset.Type == "Video" ? (HasSmallPicture(asset) ? AssetCellKind.VideoWithPoster : AssetCellKind.Video)
        : HasSmallPicture(asset) ? AssetCellKind.Thumbnail
        : AssetCellKind.NoThumbnail;

    // The server gives a link to the small picture only when the thumbnail job has made it (photo or video poster).
    private static bool HasSmallPicture(AssetSummary asset) => asset is { ThumbStatus: "Ready", Urls.Small: not null };

    /// <summary>What a screen reader says for a cell: "Photo, 28 December 2024" or "Video, 28 December 2024" (always English).</summary>
    public static string LabelFor(AssetSummary asset) =>
        (asset.Type == "Video" ? "Video, " : "Photo, ") + asset.TakenAtLocal.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}

/// <summary>
/// One month of the timeline: what the server said about it (month, number of photos) and what we have
/// loaded of it so far. Only <see cref="TimelineState"/> changes it; the page reads it.
/// </summary>
public sealed class MonthState
{
    private readonly List<AssetSummary> _items = [];

    internal MonthState(string key, int count)
    {
        Key = key;
        Label = LabelFor(key);
        Count = count;
    }

    /// <summary>The month as <c>yyyy-MM</c>, for example <c>2026-12</c>.</summary>
    public string Key { get; }

    /// <summary>The month in words, for example "December 2026".</summary>
    public string Label { get; }

    /// <summary>How many photos and videos the month has. Made exact when the last page has arrived.</summary>
    public int Count { get; internal set; }

    /// <summary>"52 items" ("1 item" for one).</summary>
    public string CountText => Count == 1 ? "1 item" : string.Create(CultureInfo.InvariantCulture, $"{Count} items");

    /// <summary>The photos and videos loaded so far, newest first. Empty until the month comes near.</summary>
    public IReadOnlyList<AssetSummary> Items => _items;

    /// <summary>The cursor for the next page. Null when there is none (not loaded yet, or complete).</summary>
    public string? NextCursor { get; private set; }

    /// <summary>The first page has arrived.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>The last page has arrived: nothing more to load.</summary>
    public bool IsComplete => IsLoaded && NextCursor is null;

    /// <summary>A page of this month is being asked for now.</summary>
    public bool IsLoading { get; internal set; }

    /// <summary>The month is on or near the screen (set by the page, from the browser's scroll watching).</summary>
    public bool IsNear { get; internal set; }

    /// <summary>The end of the loaded part (where the next page would start) is on or near the screen.</summary>
    public bool IsRestNear { get; internal set; }

    /// <summary>Why the last page could not be loaded, or null. The loader leaves a month with an error alone until "Try again".</summary>
    public string? Error { get; internal set; }

    /// <summary>Goes up each time something the page shows has changed, so the page can skip months that did not change.</summary>
    public int Version { get; internal set; }

    /// <summary>Goes up when the loaded part is thrown away. An answer for an older generation is ignored.</summary>
    internal int Generation { get; private set; }

    /// <summary>The month needs a page now: its first page (it is near) or the next one (the rest is near).</summary>
    internal bool WantsPage => Error is null && ((!IsLoaded && IsNear) || (IsLoaded && !IsComplete && IsRestNear));

    /// <param name="skipped">
    /// How many items of the page were left out because they were moved to the trash meanwhile. A page that is empty
    /// only for that reason is not the end of the month: its cursor is kept.
    /// </param>
    internal void AddPage(IReadOnlyList<AssetSummary> items, string? nextCursor, int skipped = 0)
    {
        _items.AddRange(items);
        // An empty page with a cursor would make the loader ask forever: treat it as the end.
        NextCursor = items.Count == 0 && skipped == 0 ? null : nextCursor;
        IsLoaded = true;
        Error = null;

        // The old "rest of the month" block is gone: a new one sits further down. Until the browser says that the
        // new one is near too, it is not. Without this the loader would load page after page until the month is full.
        IsRestNear = false;
        Count = IsComplete ? _items.Count : Math.Max(Count, _items.Count);
        Version++;
    }

    /// <summary>
    /// Takes one loaded item out (it went to the trash). The month has one item less. The next-page cursor stays as it
    /// is: it points at a place in the month (time and id), not at a number, so it is still right.
    /// </summary>
    internal void RemoveAt(int index)
    {
        _items.RemoveAt(index);
        Count = IsComplete ? _items.Count : Math.Max(_items.Count, Count - 1);
        Version++;
    }

    /// <summary>
    /// Takes these items out (they went to the trash together). The ones that are not loaded here still count: the month has as many items less.
    /// </summary>
    internal void RemoveMany(IReadOnlySet<Guid> ids)
    {
        _items.RemoveAll(item => ids.Contains(item.Id));
        Count = IsComplete ? _items.Count : Math.Max(_items.Count, Count - ids.Count);
        Version++;
    }

    /// <summary>Throws the loaded photos away (the month keeps its count and its place). It loads again when it comes near.</summary>
    internal void Drop()
    {
        _items.Clear();
        NextCursor = null;
        IsLoaded = false;
        Error = null;
        Generation++;
        Version++;
    }

    /// <summary>"2026-12" becomes "December 2026", always in English. A text that is not a month is shown as it is.</summary>
    public static string LabelFor(string key) =>
        DateTime.TryParseExact(key, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? month.ToString("MMMM yyyy", CultureInfo.InvariantCulture)
            : key;
}
