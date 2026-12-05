using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Server.Uploads;

/// <summary>
/// Deletes unfinished uploads in uploads/tmp that got no data for UploadExpirationHours.
/// <para>
/// Only UNFINISHED uploads are deleted. A finished upload that is still in uploads/tmp (because the
/// server shut down while saving it) is never deleted here; the startup check will save it.
/// </para>
/// </summary>
public sealed class UploadCleanup(StorageLayout layout, ILogger<UploadCleanup> logger)
{
    /// <returns>How many uploads were deleted.</returns>
    public async Task<int> RemoveExpiredAsync(CancellationToken cancellationToken)
    {
        // No user is logged in here, so this store can delete uploads but not create them.
        var store = UploadStore.Open(layout.UploadsTmp, ownerId: null);

        // tusdotnet only removes uploads that are both expired and not complete.
        var removed = await store.RemoveExpiredFilesAsync(cancellationToken);
        if (removed > 0)
        {
            logger.LogInformation("Deleted {Count} unfinished uploads that got no data for a long time", removed);
        }

        return removed;
    }
}

/// <summary>
/// Runs <see cref="UploadCleanup"/> when the server starts, and then every UploadCleanupIntervalMinutes.
/// </summary>
internal sealed class UploadCleanupHostedService(
    UploadCleanup cleanup,
    IOptions<PhotoLibraryOptions> options,
    TimeProvider time,
    ILogger<UploadCleanupHostedService> logger) : BackgroundService
{
    /// <summary>
    /// The first clean-up runs here, before the server accepts requests. The server is often off for
    /// days, so expired uploads are most likely right after a start.
    /// </summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await RunOnceAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(options.Value.UploadCleanupIntervalMinutes);
        using var timer = new PeriodicTimer(interval, time);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server is shutting down: a normal stop.
        }
    }

    /// <summary>A failed clean-up must not stop the server; it is tried again next time.</summary>
    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await cleanup.RemoveExpiredAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Deleting expired uploads failed. It is tried again later");
        }
    }
}
