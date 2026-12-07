using System.Collections.Concurrent;
using ImageMagick;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Core.Video;

namespace PhotoLibrary.Core.Tests.Video;

/// <summary>
/// A pretend FFmpeg for tests. It "reads" no video: it writes a plain coloured picture of the size it was told.
/// So no test needs FFmpeg to be installed.
/// </summary>
internal sealed class FakeVideoFrameReader : IVideoFrameReader
{
    private readonly ConcurrentQueue<double> _requestedSeconds = new();

    /// <summary>The picture exists only from this second on. Null: the video has no picture at all.</summary>
    public double? FirstPictureAtSeconds { get; set; } = 0;

    /// <summary>The picture exists only up to this second (a short video). Null: no end.</summary>
    public double? LastPictureAtSeconds { get; set; }

    /// <summary>The (upright) size of the picture.</summary>
    public int FrameWidth { get; set; } = 640;

    public int FrameHeight { get; set; } = 360;

    /// <summary>Given the video path, returns an error to throw for that video, or null. Used for "broken video" and "FFmpeg cannot start".</summary>
    public Func<string, Exception?> ProblemWith { get; set; } = _ => null;

    /// <summary>True: the file it writes is NOT a picture (so the image library cannot read it).</summary>
    public bool WriteBrokenPicture { get; set; }

    /// <summary>The text "ffmpeg -version" answers. Set <see cref="VersionProblem"/> to make it fail.</summary>
    public string Version { get; set; } = "ffmpeg version 9.9-fake";

    public Exception? VersionProblem { get; set; }

    /// <summary>Every time that was asked for, in order.</summary>
    public IReadOnlyList<double> RequestedSeconds => [.. _requestedSeconds];

    public Task<string> ReadVersionAsync(string ffmpegPath, CancellationToken cancellationToken) =>
        VersionProblem is null ? Task.FromResult(Version) : Task.FromException<string>(VersionProblem);

    public Task<bool> TryReadFrameAsync(
        string ffmpegPath, string videoPath, double seconds, string framePath, CancellationToken cancellationToken)
    {
        _requestedSeconds.Enqueue(seconds);

        if (ProblemWith(videoPath) is { } problem)
        {
            return Task.FromException<bool>(problem);
        }

        if (FirstPictureAtSeconds is not { } first || seconds < first || seconds > (LastPictureAtSeconds ?? double.MaxValue))
        {
            return Task.FromResult(false);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(framePath)!);
        if (WriteBrokenPicture)
        {
            File.WriteAllText(framePath, "this is not a picture");
        }
        else
        {
            using var picture = new MagickImage(MagickColors.Green, (uint)FrameWidth, (uint)FrameHeight);
            picture.Write(framePath, MagickFormat.Png);
        }

        return Task.FromResult(true);
    }
}
