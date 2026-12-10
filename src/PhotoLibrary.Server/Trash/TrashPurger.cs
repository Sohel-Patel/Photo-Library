using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Core.Trash;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Trash;

/// <summary>What one purge did.</summary>
/// <param name="Due">Items that reached TrashDays in this pass and were marked.</param>
/// <param name="Deleted">Items deleted forever (files and row gone).</param>
/// <param name="Waiting">Marked items that could not be finished now (for example a file in use). Tried again later.</param>
public sealed record PurgeResult(int Due, int Deleted, int Waiting);

/// <summary>
/// Deletes items in the trash forever: the original file, its two thumbnails and its database row.
/// This is the only code in the app that deletes an original photo.
/// </summary>
/// <remarks>
/// <para>The order (see "Safety" in docs/tasks/2.6-trash.md). For each item:</para>
/// <list type="number">
/// <item>Write the note <c>PurgeRequestedAtUtc</c> in the database (<see cref="MarkOneAsync"/> and friends).
///   From now on the item cannot be restored, and it will be finished even after a power cut.</item>
/// <item>Safety checks. The path must be inside <c>StorageRoot/library</c>. If another row uses the same file,
///   or the file there is not the size of ours, the file is NOT ours to delete: it is kept.</item>
/// <item>Delete the original file. If that fails (file in use, no permission), stop here: the row and the note
///   stay, and the next pass tries again. The row keeps counting towards the storage limits until then.</item>
/// <item>Delete the two thumbnails. If one cannot be deleted, it is left behind (thumbnails are made from the
///   original and are safe to lose; their names hold the item's unique id, so no other photo ever uses them).</item>
/// <item>Delete the row, last, and save the item's fingerprint in the same transaction (task 3.6: a photo deleted
///   forever is not backed up again). Only now does the storage limit count the space as free.</item>
/// </list>
/// <para>
/// Why the file before the row: if the row went first and the power went off, the file would stay in library/
/// with no row, and the startup check would adopt it as a new photo. The deleted photo would come back.
/// </para>
/// <para>
/// Every step may run again safely (a file that is already gone is not an error), so a pass simply goes over
/// all marked rows. Only one pass runs at a time (a lock).
/// </para>
/// </remarks>
public sealed class TrashPurger(
    IServiceScopeFactory scopes,
    StorageLayout layout,
    ThumbnailPaths thumbnailPaths,
    TrashSignal signal,
    TimeProvider time,
    IOptions<PhotoLibraryOptions> options,
    ILogger<TrashPurger> logger)
{
    /// <summary>How often a thumbnail that is in use is tried again (it is usually being sent to a browser).</summary>
    private const int ThumbnailDeleteTries = 3;

    private static readonly TimeSpan ThumbnailRetryPause = TimeSpan.FromMilliseconds(200);

    private readonly SemaphoreSlim _lock = new(1, 1);

    // ----- Step 1: the note -----

    /// <summary>
    /// "Delete forever" for one item: writes the note. Only an item of this user that is IN THE TRASH can be
    /// marked, so a photo in the timeline can never be deleted forever by one request.
    /// </summary>
    /// <returns>False if the user has no such item in the trash.</returns>
    public async Task<bool> MarkOneAsync(Guid ownerId, Guid assetId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
        var now = time.GetUtcNow().UtcDateTime;

        var marked = await db.Assets
            .Where(a => a.Id == assetId && a.OwnerId == ownerId
                && a.DeletedAtUtc != null && a.PurgeRequestedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.PurgeRequestedAtUtc, now), cancellationToken);

        if (marked == 1)
        {
            return true;
        }

        // Marked earlier already (a second click, or Empty trash): it is on its way out, which is what was asked.
        return await db.Assets.AnyAsync(
            a => a.Id == assetId && a.OwnerId == ownerId && a.PurgeRequestedAtUtc != null, cancellationToken);
    }

    /// <summary>"Empty trash": writes the note on every item in this user's trash, in one UPDATE.</summary>
    /// <returns>How many items were marked.</returns>
    public async Task<int> MarkAllAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
        var now = time.GetUtcNow().UtcDateTime;

        var marked = await db.Assets
            .Where(a => a.OwnerId == ownerId && a.DeletedAtUtc != null && a.PurgeRequestedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.PurgeRequestedAtUtc, now), cancellationToken);

        logger.LogInformation("Empty trash: {Count} items marked to be deleted forever", marked);
        return marked;
    }

    // ----- Running the steps -----

    /// <summary>
    /// One full pass (at start, every TrashPurgeIntervalMinutes, and when woken): marks every item of every user
    /// that has been in the trash for TrashDays or more, then finishes every marked item.
    /// It only compares dates, so a server that was off for weeks catches up in its first pass.
    /// </summary>
    public async Task<PurgeResult> RunPassAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var due = await MarkDueAsync(cancellationToken);
            var (deleted, waiting) = await FinishMarkedAsync(onlyAssetId: null, cancellationToken);
            var result = new PurgeResult(due, deleted, waiting);

            var level = due + deleted + waiting > 0 ? LogLevel.Information : LogLevel.Debug;
            logger.Log(level,
                "Trash purge finished in {Seconds:0.0} s: {Due} items reached {TrashDays} days in the trash, " +
                "{Deleted} deleted forever, {Waiting} waiting to be tried again",
                stopwatch.Elapsed.TotalSeconds, due, options.Value.TrashDays, deleted, waiting);
            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// After <see cref="MarkOneAsync"/>: finishes that one item now, so "Delete forever" is done when the request
    /// answers. If a pass is running right now, the item is left to the background (it is woken) instead of waiting.
    /// </summary>
    /// <returns>True if the item is completely gone now.</returns>
    public async Task<bool> TryFinishNowAsync(Guid assetId, CancellationToken cancellationToken)
    {
        if (!await _lock.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            signal.Notify();
            return false;
        }

        try
        {
            var (deleted, _) = await FinishMarkedAsync(assetId, cancellationToken);
            return deleted == 1;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Marks the items whose TrashDays are over (one UPDATE for all users).</summary>
    private async Task<int> MarkDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        DateTime? dueIfDeletedBefore = TrashRules.DueIfDeletedBeforeUtc(now, options.Value.TrashDays);

        return await db.Assets
            .Where(a => a.DeletedAtUtc != null && a.DeletedAtUtc <= dueIfDeletedBefore && a.PurgeRequestedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.PurgeRequestedAtUtc, now), cancellationToken);
    }

    /// <summary>Steps 2 to 5 for every marked item (or only <paramref name="onlyAssetId"/>). Call with the lock held.</summary>
    private async Task<(int Deleted, int Waiting)> FinishMarkedAsync(Guid? onlyAssetId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();

        var marked = await db.Assets
            .AsNoTracking()
            .Where(a => a.PurgeRequestedAtUtc != null && (onlyAssetId == null || a.Id == onlyAssetId))
            .OrderBy(a => a.PurgeRequestedAtUtc)
            .Select(a => new MarkedItem(a.Id, a.OwnerId, a.Sha256, a.RelativePath, a.SizeBytes))
            .ToListAsync(cancellationToken);

        int deleted = 0, waiting = 0;
        foreach (var item in marked)
        {
            // Between items is a safe place to stop when the server shuts down: the rest keep their note.
            cancellationToken.ThrowIfCancellationRequested();

            if (await FinishOneAsync(db, item, cancellationToken))
            {
                deleted++;
            }
            else
            {
                waiting++;
            }
        }

        return (deleted, waiting);
    }

    /// <returns>True if the item is completely gone; false if it must be tried again later.</returns>
    private async Task<bool> FinishOneAsync(PhotoLibraryDbContext db, MarkedItem item, CancellationToken cancellationToken)
    {
        // Step 2a: where is the file? Only somewhere inside StorageRoot/library, never anywhere else.
        if (!TryGetLibraryPath(item, out var fullPath))
        {
            return false;
        }

        // Step 2b + 3: the original file.
        if (!await DeleteOriginalIfOursAsync(db, item, fullPath, cancellationToken))
        {
            return false;
        }

        // Step 4: the thumbnails. A failure here does not stop the rest.
        await DeleteThumbnailAsync(item.Id, ThumbnailSize.Small);
        await DeleteThumbnailAsync(item.Id, ThumbnailSize.Preview);

        // Step 5: the row, last, and the fingerprint with it. Not cancelled from here on: the file is gone, so
        // leaving the row now would only leave work for the next pass.
        await DeleteRowAndRememberFingerprintAsync(db, item);

        logger.LogDebug("Deleted {AssetId} forever", item.Id);
        return true;
    }

    /// <summary>
    /// Step 5, in ONE database transaction: delete the row and save the fingerprint of the photo (task 3.6), so a
    /// phone does not back it up again. Both happen or neither does, so there is never a moment when the photo is
    /// in neither table. A power cut inside the transaction saves nothing; the next pass does both.
    /// This is the only place that writes a fingerprint.
    /// </summary>
    private async Task DeleteRowAndRememberFingerprintAsync(PhotoLibraryDbContext db, MarkedItem item)
    {
        var token = CancellationToken.None;
        await using var transaction = await db.Database.BeginTransactionAsync(token);

        // "Only if it still has the note": never remove a row that is not marked. Then no fingerprint either.
        var removed = await db.Assets
            .Where(a => a.Id == item.Id && a.PurgeRequestedAtUtc != null)
            .ExecuteDeleteAsync(token);

        if (removed == 1)
        {
            var now = time.GetUtcNow().UtcDateTime;

            // Already there (the same photo deleted forever twice): only the date changes, still one fingerprint.
            var updated = await db.DeletedFingerprints
                .Where(f => f.OwnerId == item.OwnerId && f.Sha256 == item.Sha256)
                .ExecuteUpdateAsync(set => set.SetProperty(f => f.DeletedAtUtc, now), token);

            if (updated == 0)
            {
                var fingerprint = new DeletedFingerprint { OwnerId = item.OwnerId, Sha256 = item.Sha256, DeletedAtUtc = now };
                db.DeletedFingerprints.Add(fingerprint);
                await db.SaveChangesAsync(token);
                db.Entry(fingerprint).State = EntityState.Detached; // this context goes on with the next item
            }
        }

        await transaction.CommitAsync(token);
    }

    /// <summary>
    /// The full path of the item's file, if it is inside StorageRoot/library. A row is never allowed to make the
    /// server delete anything else (the database, the logs, a file outside the storage folder).
    /// </summary>
    private bool TryGetLibraryPath(MarkedItem item, out string fullPath)
    {
        fullPath = "";
        try
        {
            fullPath = layout.ToFullPath(item.RelativePath); // refuses paths outside StorageRoot
        }
        catch (ArgumentException)
        {
            logger.LogWarning(
                "Not deleting {AssetId}: its path leads outside the storage root. Nothing was deleted; the row stays",
                item.Id);
            return false;
        }

        var libraryWithSeparator = layout.Library + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(libraryWithSeparator, StringComparison.Ordinal))
        {
            logger.LogWarning(
                "Not deleting {AssetId}: its path is not inside the library folder. Nothing was deleted; the row stays",
                item.Id);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Deletes the original, unless it is not ours to delete. Returns false only when the file is ours and could
    /// not be deleted (so the item must wait); true when it is gone or was kept on purpose.
    /// </summary>
    private async Task<bool> DeleteOriginalIfOursAsync(
        PhotoLibraryDbContext db, MarkedItem item, string fullPath, CancellationToken cancellationToken)
    {
        // Another row uses the same file: the file belongs to that one too. Keep it; only our row goes.
        var usedByAnotherRow = await db.Assets.AnyAsync(
            a => a.RelativePath == item.RelativePath && a.Id != item.Id, cancellationToken);
        if (usedByAnotherRow)
        {
            logger.LogWarning(
                "Deleting {AssetId} forever: its file is also used by another photo, so the file is kept", item.Id);
            return true;
        }

        if (!File.Exists(fullPath))
        {
            return true; // already gone (an earlier pass deleted it before a power cut, or it went missing)
        }

        try
        {
            // Originals are never changed, so our file still has the size we saved. Another size means this is not
            // our file (for example a new upload that got the same name after ours was deleted). Keep it.
            var length = new FileInfo(fullPath).Length;
            if (length != item.SizeBytes)
            {
                logger.LogWarning(
                    "Deleting {AssetId} forever: the file at its path has another size ({Length} bytes, ours had {SizeBytes}), " +
                    "so it is not ours and is kept", item.Id, length, item.SizeBytes);
                return true;
            }

            File.Delete(fullPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex,
                "Could not delete the file of {AssetId} (in use, or no permission). The item stays marked and is tried again later",
                item.Id);
            return false;
        }
    }

    private async Task DeleteThumbnailAsync(Guid assetId, ThumbnailSize size)
    {
        var path = thumbnailPaths.GetPath(assetId, size); // built from the id only: always inside thumbs/

        for (var attempt = 1; attempt <= ThumbnailDeleteTries; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == ThumbnailDeleteTries)
                {
                    logger.LogWarning(ex,
                        "Could not delete the {Size} thumbnail of {AssetId}. It is left behind (harmless: thumbs/ is safe to clean)",
                        size, assetId);
                    return;
                }

                await Task.Delay(ThumbnailRetryPause, CancellationToken.None);
            }
        }
    }

    private sealed record MarkedItem(Guid Id, Guid OwnerId, string Sha256, string RelativePath, long SizeBytes);
}
