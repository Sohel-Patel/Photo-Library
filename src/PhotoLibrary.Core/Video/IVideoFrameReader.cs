namespace PhotoLibrary.Core.Video;

/// <summary>
/// Asks FFmpeg for things. An interface, so tests can use a pretend FFmpeg and no test needs
/// FFmpeg to be installed.
/// </summary>
public interface IVideoFrameReader
{
    /// <summary>
    /// Runs <c>ffmpeg -version</c> and returns its first line, short, for example
    /// "ffmpeg version 9.1-full_build-www.gyan.dev".
    /// </summary>
    /// <exception cref="InvalidOperationException">FFmpeg did not run, or did not answer in time.</exception>
    Task<string> ReadVersionAsync(string ffmpegPath, CancellationToken cancellationToken);

    /// <summary>
    /// Saves ONE picture of the video, <paramref name="seconds"/> after its start, as a file at
    /// <paramref name="framePath"/>. The picture is upright (phone videos are often saved sideways with a "rotate" flag).
    /// </summary>
    /// <returns>True: the picture was written. False: the video has no picture at that time (it is shorter).</returns>
    /// <exception cref="Thumbnails.ThumbnailException">
    /// The video is broken, or FFmpeg needed more than the time limit. Trying again will not help.
    /// </exception>
    /// <remarks>
    /// Any other exception (for example, FFmpeg cannot be started) is a problem that may go away: the video is tried later.
    /// </remarks>
    Task<bool> TryReadFrameAsync(
        string ffmpegPath, string videoPath, double seconds, string framePath, CancellationToken cancellationToken);
}
