using ImageMagick;

namespace PhotoLibrary.Core.Thumbnails;

/// <summary>
/// Makes the two WebP thumbnails (small and preview) of one photo.
/// <list type="number">
/// <item>Read the original once. A big JPEG is shrunk while it is read, so a 200 MP photo is never fully in memory.</item>
/// <item>Turn it upright with the EXIF rotation, and convert its colours to sRGB (what browsers show).</item>
/// <item>Shrink it to the preview size, and the preview again to the small size.</item>
/// <item>Remove all metadata from the thumbnails (so GPS is not copied), and write them as WebP.</item>
/// </list>
/// The original is only opened for reading. It is never changed.
/// </summary>
/// <remarks>
/// This is CPU work, so the method is not async. It checks the cancellation token between the steps.
/// </remarks>
public sealed class ThumbnailGenerator(ThumbnailSettings settings)
{
    /// <summary>
    /// A JPEG is read at about this many times the preview size, never smaller. The decoder can only
    /// shrink by fixed steps (1/2, 3/8, 1/4 ...), so 2x leaves room and the preview stays sharp.
    /// </summary>
    private const int JpegReadSizeFactor = 2;

    /// <summary>
    /// Makes both thumbnails. Each file is first written as "*.tmp" and then renamed, so a sudden stop
    /// never leaves a half-written thumbnail that looks finished.
    /// </summary>
    /// <returns>The upright width and height of the original.</returns>
    /// <exception cref="ThumbnailException">The original is missing, broken or not a supported picture.</exception>
    public ThumbnailResult Create(string originalPath, string smallPath, string previewPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(originalPath))
        {
            throw new ThumbnailException($"The original '{originalPath}' does not exist.");
        }

        using var preview = ImageStep(originalPath, () => Read(originalPath, settings.PreviewPx));
        var uprightSize = GetUprightSize(preview);
        cancellationToken.ThrowIfCancellationRequested();

        ImageStep(originalPath, () => MakeUprightAndShrink(preview, settings.PreviewPx));
        cancellationToken.ThrowIfCancellationRequested();

        // The small one is made from the preview, not from the original: much less work.
        using var small = ImageStep(originalPath, preview.Clone);
        ImageStep(originalPath, () => small.Thumbnail(FitIn(settings.SmallPx)));
        cancellationToken.ThrowIfCancellationRequested();

        WriteSafely(preview, previewPath);
        WriteSafely(small, smallPath);

        return uprightSize;
    }

    /// <summary>
    /// Reads the original. Only the first frame of an animated GIF or WebP.
    /// For a JPEG, the decoder is told how big we need the picture (the "jpeg:size" hint). It then
    /// reads only a smaller version: a 200 MP photo (about 600 MB in memory) is read at about 28 MP.
    /// </summary>
    internal static MagickImage Read(string originalPath, int previewPx)
    {
        var readSettings = new MagickReadSettings
        {
            FrameIndex = 0,
            FrameCount = 1,
        };

        // Read only the header first (no pixels), to learn the type and size.
        var header = new MagickImageInfo(originalPath);
        if (header.Format == MagickFormat.Jpeg)
        {
            // Careful: if the hint is bigger than the photo on either side, the decoder makes the photo
            // BIGGER (a 5000 x 3000 photo would be read as 6875 x 4125). So never ask for more than the
            // photo has: then it can only be read smaller or at its real size.
            var readSize = (uint)(previewPx * JpegReadSizeFactor);
            var width = Math.Min(readSize, header.Width);
            var height = Math.Min(readSize, header.Height);
            readSettings.SetDefine(MagickFormat.Jpeg, "size", $"{width}x{height}");
        }

        return new MagickImage(originalPath, readSettings);
    }

    /// <summary>
    /// The size of the original, upright. BaseWidth and BaseHeight are the size in the file, even when
    /// the JPEG was read smaller. Rotations of 90° or 270° swap width and height.
    /// </summary>
    private static ThumbnailResult GetUprightSize(MagickImage image)
    {
        var width = checked((int)(image.BaseWidth > 0 ? image.BaseWidth : image.Width));
        var height = checked((int)(image.BaseHeight > 0 ? image.BaseHeight : image.Height));

        var isTurnedSideways = image.Orientation is
            Orientation.LeftTop or Orientation.RightTop or Orientation.RightBottom or Orientation.LeftBottom;

        return isTurnedSideways ? new ThumbnailResult(height, width) : new ThumbnailResult(width, height);
    }

    private static void MakeUprightAndShrink(MagickImage image, int previewPx)
    {
        image.AutoOrient(); // turn the pixels; the rotation tag becomes "normal"

        // Phones often save photos in a wider colour space (Display P3). Browsers show thumbnails
        // without a colour profile as sRGB, so convert first, or the colours look pale.
        // This does nothing when the photo has no colour profile.
        image.TransformColorSpace(ColorProfiles.SRGB);

        image.Thumbnail(FitIn(previewPx));
        image.Strip(); // remove EXIF (with GPS), colour profiles and comments from the THUMBNAIL only
    }

    /// <summary>Keep the shape and fit in a square of <paramref name="px"/>. Only shrink, never enlarge.</summary>
    private static MagickGeometry FitIn(int px) => new((uint)px, (uint)px) { Greater = true };

    private void WriteSafely(IMagickImage<byte> image, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tempPath = path + ".tmp";

        try
        {
            image.Quality = (uint)settings.Quality;
            image.Write(tempPath, MagickFormat.WebP);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            File.Delete(tempPath); // does nothing if the file was never made
            throw;
        }
    }

    /// <summary>
    /// Runs one step of the picture work. An error from the image library here means the photo
    /// itself is the problem, so it becomes a <see cref="ThumbnailException"/>.
    /// One exception: "resource limit" errors (out of memory or disk) are passed on unchanged,
    /// because they may go away, and the photo should be tried again later.
    /// </summary>
    private static T ImageStep<T>(string originalPath, Func<T> step)
    {
        try
        {
            return step();
        }
        catch (MagickException ex) when (ex is not MagickResourceLimitErrorException)
        {
            throw new ThumbnailException($"'{originalPath}' cannot be made into thumbnails: {ex.Message}", ex);
        }
    }

    private static void ImageStep(string originalPath, Action step) =>
        ImageStep(originalPath, () =>
        {
            step();
            return true;
        });
}
