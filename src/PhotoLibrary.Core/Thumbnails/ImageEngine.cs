using ImageMagick;

namespace PhotoLibrary.Core.Thumbnails;

/// <summary>
/// Settings for the image library (ImageMagick) that count for the whole program.
/// The server calls <see cref="Configure"/> once at start, after the storage folders exist.
/// </summary>
public static class ImageEngine
{
    /// <param name="memoryLimitMb">
    /// Most memory for pictures. Without a limit, ImageMagick may use most of the computer's memory
    /// for one huge photo. With a limit, it works through temporary files instead: slower, but safe.
    /// </param>
    /// <param name="tempFolder">
    /// Where those temporary files go: thumbs/tmp, so the app writes only inside the storage root.
    /// The folder must already exist.
    /// </param>
    public static void Configure(int memoryLimitMb, string tempFolder)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(memoryLimitMb, 1);

        ResourceLimits.Memory = (ulong)memoryLimitMb * 1024 * 1024;
        MagickNET.SetTempDirectory(tempFolder);
    }

    /// <summary>The memory limit now in use, in bytes.</summary>
    public static ulong MemoryLimitBytes => ResourceLimits.Memory;
}
