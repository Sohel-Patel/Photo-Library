using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Video;

namespace PhotoLibrary.Server.Thumbnails;

/// <summary>
/// At server start: looks for FFmpeg, runs <c>ffmpeg -version</c> once (10 seconds at most), tells
/// <see cref="VideoTools"/> the result, and writes ONE clear line to the log.
/// FFmpeg is optional. Without it everything works, only videos get no picture.
/// </summary>
public sealed class VideoToolsStarter(
    VideoTools tools,
    IVideoFrameReader frameReader,
    IOptions<PhotoLibraryOptions> options,
    ILogger<VideoToolsStarter> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        tools.SetNotFound();

        var location = FfmpegLocator.Locate(options.Value.FfmpegPath);
        if (location.Path is not { } path)
        {
            // A wrong setting is a mistake of the owner (warning). No FFmpeg and no setting is normal.
            logger.Log(location.SettingIsWrong ? LogLevel.Warning : LogLevel.Information, "{Problem}", location.Problem);
            return;
        }

        string version;
        try
        {
            version = await frameReader.ReadVersionAsync(path, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("FFmpeg not found: '{Path}' does not run ({Reason}). Video posters are skipped.", path, ex.Message);
            return;
        }

        tools.SetFound(path, version);
        logger.LogInformation("FFmpeg found: {Version} ({Path})", version, path);
    }
}
