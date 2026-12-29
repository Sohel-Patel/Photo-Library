using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Engine;

/// <summary>What a change of the backup choice would do, for the question on the screen. Read only: nothing has changed yet.</summary>
/// <param name="AddedCount">Items the change adds to the backup and that the next backup would send.</param>
/// <param name="AddedBytes">Their size.</param>
/// <param name="StayOnServer">Different photos and videos that leave the backup and are on the server already (they stay there).</param>
public sealed record ChoiceChange(int AddedCount, long AddedBytes, int StayOnServer);

/// <summary>The part of the engine for a change of the backup choice (task 5.2d).</summary>
public sealed partial class BackupEngine
{
    /// <summary>True when the numbers in the list belong to another choice: the phone must be scanned before they are shown.</summary>
    public Task<bool> NeedsScanForAsync(BackupChoice choice, CancellationToken cancellationToken) =>
        _store.NeedsScanForAsync(choice, cancellationToken);

    /// <summary>True when a backup has ever been started on this phone.</summary>
    public async Task<bool> HasRunBeforeAsync(CancellationToken cancellationToken) =>
        (await _store.ListRunsAsync(1, cancellationToken)).Count > 0;

    /// <summary>
    /// Sorts the list for <paramref name="choice"/> at once, without a backup: the phone is scanned, and nothing is read, fingerprinted or
    /// sent. False when a run is going on or the phone does not give the photos (a partial list would make photos look "gone").
    /// A half upload of an item that is now outside the choice is dropped on the server too (best effort, like in a run).
    /// </summary>
    public async Task<bool> ScanForChoiceAsync(BackupChoice choice, CancellationToken cancellationToken)
    {
        if (!_media.ReadsOriginals || Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return false;
        }

        try
        {
            var scan = await PhoneScanner.ScanAsync(_media, _store, choice, cancellationToken);
            await _store.SetPendingSkippedAsync(scan.PendingSkipped, cancellationToken);

            // Not waited for: the server may be off, and the numbers must not wait for it. It clears old half uploads by itself too.
            foreach (var upload in scan.AbandonedUploads)
            {
                _ = DropQuietlyAsync(upload.UploadPath);
            }

            return true;
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task DropQuietlyAsync(string uploadPath)
    {
        try
        {
            _ = await _tus.DeleteAsync(uploadPath, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Best effort.
        }
    }

    /// <summary>Counts what a change from <paramref name="from"/> to <paramref name="to"/> would do. The phone and the list are only read.</summary>
    public async Task<ChoiceChange> PreviewChoiceAsync(BackupChoice from, BackupChoice to, CancellationToken cancellationToken)
    {
        var rows = (await _store.ListAsync(null, includeGone: true, cancellationToken)).ToDictionary(i => i.ItemId, StringComparer.Ordinal);
        var onServer = rows.Values
            .Where(i => i.State == BackupItemState.Confirmed && i.HasValidFingerprint)
            .Select(i => i.Sha256!)
            .ToHashSet(StringComparer.Ordinal);
        var staying = new HashSet<string>(StringComparer.Ordinal);
        var added = 0;
        long addedBytes = 0;

        await foreach (var item in _media.ListAsync(cancellationToken).WithCancellation(cancellationToken))
        {
            var was = CameraFolderRules.IsInChoice(from, item);
            var willBe = CameraFolderRules.IsInChoice(to, item);
            if (item.IsPending || was == willBe)
            {
                continue;
            }

            rows.TryGetValue(item.Id, out var row);
            var sameFile = row is not null && row.SizeBytes == item.SizeBytes && row.ModifiedMs == item.ModifiedUnixMs;
            var isOnServer = sameFile && row!.State == BackupItemState.Confirmed;

            if (was)
            {
                if (isOnServer)
                {
                    staying.Add(row!.Sha256 ?? row.ItemId);
                }

                continue;
            }

            // Added. Not counted: what the server has, and what the next backup would not send anyway.
            var willNotBeSent = isOnServer
                || (sameFile && row!.State is BackupItemState.TooBig or BackupItemState.NotAccepted or BackupItemState.DeletedOnServer)
                || (sameFile && row!.HasValidFingerprint && onServer.Contains(row.Sha256!));
            if (!willNotBeSent)
            {
                added++;
                addedBytes += item.SizeBytes;
            }
        }

        return new ChoiceChange(added, addedBytes, staying.Count);
    }
}
