using System.ComponentModel;
using System.Globalization;
using PhotoLibrary.Core.Thumbnails;

namespace PhotoLibrary.Core.Video;

/// <summary>
/// The real <see cref="IVideoFrameReader"/>: starts the ffmpeg program.
/// Nothing is changed in the video: it is only read.
/// </summary>
/// <param name="frameTimeLimit">The most time ffmpeg may take for one picture (setting VideoFrameTimeoutSeconds).</param>
public sealed class FfmpegFrameReader(TimeSpan frameTimeLimit) : IVideoFrameReader
{
    private static readonly TimeSpan VersionTimeLimit = TimeSpan.FromSeconds(10);

    /// <summary>The line that "ffmpeg -version" starts with is followed by a copyright text: cut it off.</summary>
    private const string CopyrightMark = " Copyright";

    public async Task<string> ReadVersionAsync(string ffmpegPath, CancellationToken cancellationToken)
    {
        ProcessOutput result;
        try
        {
            result = await ProcessRunner.RunAsync(ffmpegPath, ["-version"], VersionTimeLimit, cancellationToken);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"'{ffmpegPath}' cannot be started: {ex.Message}", ex);
        }

        if (result.TimedOut)
        {
            throw new InvalidOperationException($"'{ffmpegPath}' did not answer within {VersionTimeLimit.TotalSeconds:0} seconds.");
        }

        if (result.ExitCode != 0 || !result.FirstLine.StartsWith("ffmpeg version", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"'{ffmpegPath}' does not look like ffmpeg (exit code {result.ExitCode}).");
        }

        var cut = result.FirstLine.IndexOf(CopyrightMark, StringComparison.Ordinal);
        return (cut > 0 ? result.FirstLine[..cut] : result.FirstLine).Trim();
    }

    public async Task<bool> TryReadFrameAsync(
        string ffmpegPath, string videoPath, double seconds, string framePath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(framePath)!);
        File.Delete(framePath); // an old picture must not look like a new one

        // "-ss" before "-i" jumps straight to that time. "file:" makes ffmpeg read the path as a file
        // in every case, never as some other kind of address. ffmpeg turns the picture upright by itself.
        string[] arguments =
        [
            "-hide_banner", "-loglevel", "error", "-nostdin",
            "-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", "file:" + videoPath,
            "-frames:v", "1", "-an", "-sn", "-dn", "-y",
            framePath,
        ];

        ProcessOutput result;
        try
        {
            result = await ProcessRunner.RunAsync(ffmpegPath, arguments, frameTimeLimit, cancellationToken);
        }
        catch (Win32Exception ex)
        {
            // Not the video's fault (ffmpeg was removed or is not allowed to run): the video is tried again later.
            throw new InvalidOperationException($"'{ffmpegPath}' cannot be started: {ex.Message}", ex);
        }

        if (result.TimedOut)
        {
            DeleteQuietly(framePath);
            throw new ThumbnailException(
                $"FFmpeg needed more than {frameTimeLimit.TotalSeconds:0} seconds to read '{Path.GetFileName(videoPath)}', so it was stopped.");
        }

        if (result.ExitCode != 0)
        {
            DeleteQuietly(framePath);
            var why = result.LastLines.Length > 0 ? result.LastLines : "no message";
            throw new ThumbnailException(
                $"FFmpeg cannot read '{Path.GetFileName(videoPath)}' (exit code {result.ExitCode}): {why}");
        }

        // Exit code 0 and no file: the video ended before that time.
        var hasPicture = File.Exists(framePath) && new FileInfo(framePath).Length > 0;
        if (!hasPicture)
        {
            DeleteQuietly(framePath);
        }

        return hasPicture;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover file in thumbs/tmp is deleted at the next start.
        }
    }
}
