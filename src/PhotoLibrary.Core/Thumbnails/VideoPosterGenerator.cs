using PhotoLibrary.Core.Video;

namespace PhotoLibrary.Core.Thumbnails;

/// <summary>
/// Makes the two WebP thumbnails (small and preview) of one VIDEO: the "poster", a picture of the video.
/// <list type="number">
/// <item>Ask FFmpeg for one picture, <see cref="PosterSeconds"/> after the start. If the video has no picture
/// there (it is shorter), ask for the very first picture.</item>
/// <item>Give that picture to <see cref="ThumbnailGenerator"/>, which makes the same files as for a photo.</item>
/// <item>Delete the temporary picture, also after an error.</item>
/// </list>
/// The video is only read. It is never changed.
/// </summary>
public sealed class VideoPosterGenerator(
    IVideoFrameReader frameReader,
    VideoTools tools,
    ThumbnailGenerator thumbnailGenerator,
    ThumbnailPaths paths)
{
    /// <summary>
    /// The poster shows the video this many seconds after its start. The very first picture is often black
    /// (a fade-in) or blurred. Not a setting: choosing the picture is not part of the first version.
    /// </summary>
    internal const double PosterSeconds = 1;

    /// <returns>The upright width and height of the video (from the picture).</returns>
    /// <exception cref="ThumbnailException">The video is broken, has no picture at all, or FFmpeg needed too long.</exception>
    public async Task<ThumbnailResult> CreateAsync(
        Guid assetId, string videoPath, string smallPath, string previewPath, CancellationToken cancellationToken)
    {
        if (tools.FfmpegPath is not { } ffmpegPath)
        {
            throw new InvalidOperationException("FFmpeg was not found, so no poster can be made.");
        }

        if (!File.Exists(videoPath))
        {
            throw new ThumbnailException($"The original '{videoPath}' does not exist.");
        }

        var framePath = paths.GetFramePath(assetId);
        try
        {
            var hasPicture = await frameReader.TryReadFrameAsync(ffmpegPath, videoPath, PosterSeconds, framePath, cancellationToken)
                          || await frameReader.TryReadFrameAsync(ffmpegPath, videoPath, 0, framePath, cancellationToken);

            if (!hasPicture)
            {
                throw new ThumbnailException($"'{Path.GetFileName(videoPath)}' has no picture that can be read.");
            }

            return thumbnailGenerator.Create(framePath, smallPath, previewPath, cancellationToken);
        }
        finally
        {
            DeleteFrame(framePath);
        }
    }

    private static void DeleteFrame(string framePath)
    {
        try
        {
            File.Delete(framePath); // does nothing if it was never made
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover file in thumbs/tmp is deleted at the next start.
        }
    }
}
