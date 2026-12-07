namespace PhotoLibrary.Core.Video;

/// <summary>
/// What the server knows about FFmpeg: found or not, where, and which version.
/// One instance for the whole server. It is filled once at start, before the thumbnail job runs.
/// </summary>
/// <remarks>
/// Until it is filled, FFmpeg counts as "not found", so videos are simply left for later.
/// </remarks>
public sealed class VideoTools
{
    private volatile State _state = new(null, null);

    /// <summary>True: FFmpeg was found and it runs, so videos can get posters.</summary>
    public bool FfmpegFound => _state.Path is not null;

    /// <summary>The full path of ffmpeg. Null when it was not found.</summary>
    public string? FfmpegPath => _state.Path;

    /// <summary>The version line of ffmpeg, for example "ffmpeg version 9.1-full_build". Null when not found.</summary>
    public string? FfmpegVersion => _state.Version;

    public void SetFound(string path, string version) => _state = new State(path, version);

    public void SetNotFound() => _state = new State(null, null);

    private sealed record State(string? Path, string? Version);
}
