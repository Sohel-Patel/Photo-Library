using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Database;

/// <summary>
/// Copies the database to <c>backups/db/daily-*.db</c> when the last copy is a day old. The start copy
/// (<see cref="DatabaseInitializerHostedService"/>) counts as the first one, so the day begins at the start.
/// </summary>
/// <remarks>
/// A failed copy is only logged: photos matter more than the copy, so the server goes on. The copy stays due,
/// and the next look (an hour later) tries again.
/// </remarks>
public sealed class DailyDatabaseCopier(
    StorageLayout layout,
    TimeProvider time,
    IOptions<PhotoLibraryOptions> options,
    ILogger<DailyDatabaseCopier> logger)
{
    private DateTime _lastCopyUtc = time.GetUtcNow().UtcDateTime; // made when the server starts

    /// <summary>Makes a copy when one is due. Returns its path, or null when nothing was due or the copy failed.</summary>
    public async Task<string?> CopyIfDueAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var age = now - _lastCopyUtc;
        if (age >= TimeSpan.Zero && age < TimeSpan.FromHours(options.Value.DatabaseCopyIntervalHours))
        {
            return null; // a negative age: somebody set the computer's clock back. Copy now, or we could wait for years.
        }

        try
        {
            var copy = await DatabaseBackup.CreateDailyAsync(layout, options.Value.DatabaseDailyCopiesToKeep, now, cancellationToken);
            if (copy is null)
            {
                logger.LogError("The daily database copy failed: {DatabaseFile} is not there (is the disk connected?). It is tried again later", layout.DatabaseFile);
                return null;
            }

            _lastCopyUtc = now;
            logger.LogInformation("Daily database copy made: {BackupFile}", copy);
            return copy;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "The daily database copy failed. The server goes on, and it is tried again later");
            return null;
        }
    }
}

/// <summary>Asks <see cref="DailyDatabaseCopier"/> once an hour whether a copy is due.</summary>
/// <remarks>
/// Every hour and not "wait 24 hours": a computer that slept in between is noticed soon after it wakes up, and a
/// failed copy is tried again on the same day.
/// </remarks>
internal sealed class DailyDatabaseCopyHostedService(DailyDatabaseCopier copier, TimeProvider time) : BackgroundService
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(LookEvery, time, stoppingToken);
                await copier.CopyIfDueAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server is shutting down: a normal stop.
        }
    }
}
