using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Core.Thumbnails;

/// <summary>How big and how good the thumbnails are. The values come from config.</summary>
/// <param name="SmallPx">The small thumbnail fits in a square of this many pixels.</param>
/// <param name="PreviewPx">The preview fits in a square of this many pixels.</param>
/// <param name="Quality">WebP quality, 1 to 100.</param>
public sealed record ThumbnailSettings(int SmallPx, int PreviewPx, int Quality)
{
    public static ThumbnailSettings FromOptions(PhotoLibraryOptions options) =>
        new(options.ThumbnailSmallPx, options.ThumbnailPreviewPx, options.ThumbnailQuality);
}
