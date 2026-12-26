using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Thumbnails;

/// <summary>
/// Where the thumbnails of an asset are saved:
/// <c>thumbs/&lt;ab&gt;/&lt;assetId&gt;-small.webp</c> and <c>thumbs/&lt;ab&gt;/&lt;assetId&gt;-preview.webp</c>,
/// where &lt;ab&gt; is the first 2 characters of the asset id.
/// </summary>
/// <remarks>
/// The path is built only from the asset id, which the server made itself. The client's file name is
/// never used. The 2-character subfolder spreads the files over 256 folders, so no single folder
/// gets hundreds of thousands of files (that makes some file systems slow).
/// </remarks>
public sealed class ThumbnailPaths(StorageLayout layout)
{
    /// <summary>The folder that holds both thumbnails of the asset.</summary>
    public string GetFolder(Guid assetId) =>
        Path.Combine(layout.Thumbs, assetId.ToString("D")[..2]);

    /// <summary>The full path of one thumbnail of the asset.</summary>
    public string GetPath(Guid assetId, ThumbnailSize size)
    {
        var suffix = size switch
        {
            ThumbnailSize.Small => "small",
            ThumbnailSize.Preview => "preview",
            _ => throw new ArgumentOutOfRangeException(nameof(size), size, "Unknown thumbnail size."),
        };

        return Path.Combine(GetFolder(assetId), $"{assetId:D}-{suffix}.webp");
    }

    /// <summary>
    /// Where the temporary picture of a video is saved while its poster is made (<c>thumbs/tmp/&lt;assetId&gt;-frame.bmp</c>).
    /// BMP, not PNG: our own small FFmpeg can write BMP without any extra library. It is deleted right after. A leftover from a sudden stop is deleted when the server starts.
    /// </summary>
    public string GetFramePath(Guid assetId) =>
        Path.Combine(layout.ThumbsTmp, $"{assetId:D}-frame.bmp");
}
