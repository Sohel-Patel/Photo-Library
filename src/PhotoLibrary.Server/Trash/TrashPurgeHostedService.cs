using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Trash;

/// <summary>
/// Runs <see cref="TrashPurger.RunPassAsync"/>: once when the server starts, then every TrashPurgeIntervalMinutes,
/// and at once when <see cref="TrashSignal"/> rings (Empty trash).
/// </summary>
/// <remarks>
/// The first pass runs in <see cref="StartAsync"/>, so it is finished BEFORE the server accepts requests:
/// <list type="bullet">
/// <item>the server is often off for days, so items that reached their 30 days are deleted right at the start;</item>
/// <item>an item whose file was deleted just before a power cut gets its row removed before any upload can
///   take the same file name (the startup check before it has already saved the leftover uploads).</item>
/// </list>
/// It is registered after the startup check and before the thumbnail job.
/// </remarks>
internal sealed class TrashPurgeHostedService(
    TrashPurger purger,
    TrashSignal signal,
    IOptions<PhotoLibraryOptions> options,
    ILogger<TrashPurgeHostedService> logger) : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await RunOnceAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(options.Value.TrashPurgeIntervalMinutes);
        try
        {
            while (true)
            {
                await signal.WaitAsync(interval, stoppingToken);
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server is shutting down: a normal stop. Unfinished items keep their note.
        }
    }

    /// <summary>A failed pass must not stop the server; every marked item is tried again next time.</summary>
    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await purger.RunPassAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The trash purge failed. It is tried again later");
        }
    }
}
