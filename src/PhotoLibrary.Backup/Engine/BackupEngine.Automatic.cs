using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Engine;

/// <summary>What an automatic backup asks the phone before it asks the server (task 5.3b).</summary>
public sealed partial class BackupEngine
{
    /// <summary>True when "Backup now" was tapped at least once for this server and account.</summary>
    public Task<bool> HasRunByHandAsync(BackupTarget target, CancellationToken cancellationToken) => _store.HasRunByHandAsync(target, cancellationToken);

    /// <summary>
    /// Scans the phone and says what is not backed up yet. Nothing is sent to the server, not even the end of a half upload (the server clears
    /// old ones by itself). Null when a run is going on or the phone does not give the photos.
    /// </summary>
    public async Task<WaitingWork?> LookForWorkAsync(BackupTarget target, BackupChoice choice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!_media.ReadsOriginals || Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return null;
        }

        try
        {
            // Another server or account than the last run: nothing is backed up there yet, whatever the list said before.
            await _store.BindTargetAsync(target, cancellationToken);

            var scan = await PhoneScanner.ScanAsync(_media, _store, choice, cancellationToken);
            await _store.SetPendingSkippedAsync(scan.PendingSkipped, cancellationToken);

            var items = await _store.ListAsync(null, includeGone: false, cancellationToken);
            var waiting = items.Count(i =>
                !scan.PendingItemIds.Contains(i.ItemId)
                && i.State is BackupItemState.New or BackupItemState.Hashed or BackupItemState.Uploading);

            return new WaitingWork(
                waiting,
                await _store.OldestWaitingAsync(cancellationToken),
                await _store.LastFullBackupAsync(target, cancellationToken));
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }
}
