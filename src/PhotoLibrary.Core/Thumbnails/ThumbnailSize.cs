namespace PhotoLibrary.Core.Thumbnails;

/// <summary>The two thumbnails every photo gets.</summary>
public enum ThumbnailSize
{
    /// <summary>For the grid of photos (ThumbnailSmallPx, 400 px by default).</summary>
    Small,

    /// <summary>For the full-screen viewer (ThumbnailPreviewPx, 1920 px by default).</summary>
    Preview,
}
