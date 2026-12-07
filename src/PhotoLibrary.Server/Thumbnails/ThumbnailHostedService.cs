using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Core.Thumbnails;

namespace PhotoLibrary.Server.Thumbnails;

/// <summary>
/// The thumbnail job in the background. It runs <see cref="ThumbnailJob"/>:
/// <list type="bullet">
/// <item>right after the server starts (photos that were still waiting when it stopped),</item>
/// <item>when a saved upload rings the <see cref="ThumbnailSignal"/>,</item>
/// <item>and every ThumbnailCheckIntervalMinutes, as a safety net.</item>
/// </list>
/// </summary>
public sealed class ThumbnailHostedService(
    ThumbnailJob job,
    ThumbnailSignal signal,
    VideoToolsStarter videoToolsStarter,
    StorageLayout layout,
    IOptions<PhotoLibraryOptions> options,
    ILogger<ThumbnailHostedService> logger) : BackgroundService
{
    /// <summary>
    /// Runs before the server accepts requests: set up the image library, clean its temp folder and look
    /// for FFmpeg. Quick (FFmpeg is asked once, 10 seconds at most), so it does not slow down the start.
    /// The thumbnails themselves are made later, in the background.
    /// </summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        ImageEngine.Configure(options.Value.ThumbnailMemoryLimitMb, layout.ThumbsTmp);
        DeleteLeftoverTempFiles(); // also the pictures of videos (thumbs/tmp/<id>-frame.png) left by a sudden stop
        await videoToolsStarter.RunAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(options.Value.ThumbnailCheckIntervalMinutes);

        try
        {
            while (true)
            {
                await RunOnceAsync(stoppingToken);
                await signal.WaitAsync(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server is shutting down: a normal stop. Photos not finished stay Pending.
        }
    }

    /// <summary>An error must not stop the job for good; it is tried again at the next wake-up.</summary>
    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await job.RunUntilDoneAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The thumbnail job failed. It is tried again later");
        }
    }

    /// <summary>
    /// The image library deletes its temp files itself, but a sudden stop (power cut) can leave some.
    /// They can be big, and nothing uses them before the job starts, so delete them now.
    /// </summary>
    private void DeleteLeftoverTempFiles()
    {
        foreach (var file in Directory.EnumerateFiles(layout.ThumbsTmp))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not delete the old temp file {File}", file);
            }
        }
    }
}
