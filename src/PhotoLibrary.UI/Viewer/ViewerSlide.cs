using PhotoLibrary.Contracts.Assets;

namespace PhotoLibrary.UI.Viewer;

/// <summary>
/// One picture of the viewer's row of slides: the shown item (<see cref="Offset"/> 0), the one before it (-1) or the one after it
/// (+1). While a finger drags, the neighbours slide in beside the shown item, so they must be on the page already.
/// Only the shown item (offset 0) gets a real video player; a neighbour video is only its poster.
/// </summary>
public sealed record ViewerSlide(int Offset, AssetSummary Asset)
{
    /// <summary>The shown item (not a neighbour).</summary>
    public bool IsCurrent => Offset == 0;

    /// <summary>How to show this item.</summary>
    public ViewerKind Kind => Asset switch
    {
        { Type: "Video" } => ViewerKind.Video,
        { ThumbStatus: "Ready", Urls.Preview: not null } => ViewerKind.Photo,
        _ => ViewerKind.PhotoWithoutPreview,
    };

    /// <summary>The small thumbnail: it is in the browser cache from the grid, so it shows at once while the preview loads.</summary>
    public string? PlaceholderUrl => Kind == ViewerKind.Photo ? Asset.Urls.Small : null;

    /// <summary>The 1,920 px preview of a photo. Photos never load the original.</summary>
    public string? PreviewUrl => Kind == ViewerKind.Photo ? Asset.Urls.Preview : null;

    /// <summary>The original of a video, for the video tag. Only the shown item uses it.</summary>
    public string? VideoUrl => Kind == ViewerKind.Video ? NoneIfEmpty(Asset.Urls.Original) : null;

    /// <summary>The 1,920 px poster of a video (the picture shown before Play), or null when the video has no poster.</summary>
    public string? PosterUrl => Kind == ViewerKind.Video && HasPoster ? Asset.Urls.Preview : null;

    /// <summary>The small poster of a video: in the browser cache from the grid, so it shows while the big poster loads.</summary>
    public string? PosterPlaceholderUrl => Kind == ViewerKind.Video && HasPoster ? Asset.Urls.Small : null;

    private bool HasPoster => Asset is { Type: "Video", ThumbStatus: "Ready", Urls: { Small: not null, Preview: not null } };

    // FileLinks gives an empty original link when the server sent one that must not be used.
    private static string? NoneIfEmpty(string? link) => string.IsNullOrEmpty(link) ? null : link;
}
