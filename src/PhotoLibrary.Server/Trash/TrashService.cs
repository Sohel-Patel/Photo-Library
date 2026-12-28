using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Trash;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Core.Trash;
using PhotoLibrary.Data;
using PhotoLibrary.Server.Assets;
using PhotoLibrary.Server.Thumbnails;

namespace PhotoLibrary.Server.Trash;

/// <summary>What happened when someone asked to restore an item.</summary>
public enum RestoreResult
{
    /// <summary>It is back in the timeline (or it was never in the trash).</summary>
    Restored,

    /// <summary>No such item, or it belongs to another user.</summary>
    NotFound,

    /// <summary>Deleting it forever has already begun; it can no longer come back.</summary>
    DeletingForever,

    /// <summary>Its original file is gone, so restoring it would show a photo that cannot be opened.</summary>
    FileMissing,
}

/// <summary>
/// Moves photos and videos to the trash, brings them back, and lists the trash. Deleting forever is
/// <c>TrashPurger</c>'s job. Each change here is ONE database UPDATE (of one row, or of all the rows of a
/// "many" request), so a power cut leaves either the old state or the new one, never something in between.
/// No file is touched here.
/// </summary>
public sealed class TrashService(
    PhotoLibraryDbContext db,
    StorageLayout layout,
    FileUrlService fileUrls,
    ThumbnailSignal thumbnailSignal,
    TimeProvider time,
    IOptions<PhotoLibraryOptions> options,
    ILogger<TrashService> logger)
{
    /// <summary>
    /// Moves the user's item to the trash. Returns false if there is no such item for this user.
    /// An item that is already in the trash keeps its first date (so its 30 days do not start again).
    /// </summary>
    public async Task<bool> MoveToTrashAsync(Guid ownerId, Guid assetId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var changed = await db.Assets
            .Where(a => a.Id == assetId && a.OwnerId == ownerId && a.DeletedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.DeletedAtUtc, now), cancellationToken);

        if (changed == 1)
        {
            logger.LogInformation("Moved {AssetId} to the trash", assetId);
            return true;
        }

        // Nothing changed: either it is already in the trash (fine), or it is not this user's item.
        return await db.Assets.AnyAsync(a => a.Id == assetId && a.OwnerId == ownerId, cancellationToken);
    }

    /// <summary>Brings the user's item back from the trash into the timeline.</summary>
    public async Task<RestoreResult> RestoreAsync(Guid ownerId, Guid assetId, CancellationToken cancellationToken)
    {
        var asset = await db.Assets
            .AsNoTracking()
            .Where(a => a.Id == assetId && a.OwnerId == ownerId)
            .Select(a => new { a.DeletedAtUtc, a.PurgeRequestedAtUtc, a.RelativePath })
            .SingleOrDefaultAsync(cancellationToken);

        if (asset is null)
        {
            return RestoreResult.NotFound;
        }
        if (asset.DeletedAtUtc is null)
        {
            return RestoreResult.Restored; // not in the trash: nothing to do
        }
        if (asset.PurgeRequestedAtUtc is not null)
        {
            return RestoreResult.DeletingForever;
        }
        if (!OriginalExists(asset.RelativePath, assetId))
        {
            return RestoreResult.FileMissing;
        }

        // One transaction, so the check after the UPDATE sees exactly what the UPDATE left behind (as in RestoreManyAsync).
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // "Only if deleting forever has not begun": the purge sets its note with one UPDATE too, and SQLite
        // runs writes one after the other. So if both happen at the same moment, exactly one of them wins.
        var changed = await db.Assets
            .Where(a => a.Id == assetId && a.OwnerId == ownerId
                && a.DeletedAtUtc != null && a.PurgeRequestedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.DeletedAtUtc, (DateTime?)null), cancellationToken);

        var inTimeline = changed == 1 || await db.Assets.AnyAsync(
            a => a.Id == assetId && a.OwnerId == ownerId && a.DeletedAtUtc == null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        if (changed == 0)
        {
            // Something changed between our read and our write. In the timeline: someone else restored it. Not there:
            // deleting it forever has begun, or is even finished (the row is gone), so never say "restored".
            return inTimeline ? RestoreResult.Restored : RestoreResult.DeletingForever;
        }

        logger.LogInformation("Restored {AssetId} from the trash", assetId);

        // The thumbnail job skips the trash. A photo that was still waiting for its thumbnails gets them now.
        thumbnailSignal.Notify();
        return RestoreResult.Restored;
    }

    /// <summary>
    /// Moves many of the user's items to the trash in one step (task 5.1). Items that are already there keep their first date.
    /// </summary>
    /// <param name="ids">Each id once (the endpoint sees to that).</param>
    public async Task<TrashManyResponse> MoveManyToTrashAsync(
        Guid ownerId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;

        // One transaction, so the answer says exactly what this UPDATE left behind: SQLite lets nobody else write in between.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The owner is part of the command itself: another person's id simply matches no row.
        var changed = await db.Assets
            .Where(a => a.OwnerId == ownerId && ids.Contains(a.Id) && a.DeletedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.DeletedAtUtc, now), cancellationToken);

        var mine = (await db.Assets
            .Where(a => a.OwnerId == ownerId && ids.Contains(a.Id))
            .Select(a => a.Id)
            .ToListAsync(cancellationToken)).ToHashSet();

        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Moved {Count} items to the trash in one request ({Asked} asked)", changed, ids.Count);
        return new TrashManyResponse(
            InTrash: ids.Where(mine.Contains).ToList(),
            NotFound: ids.Where(id => !mine.Contains(id)).ToList())
        {
            TrashDays = options.Value.TrashDays,
        };
    }

    /// <summary>
    /// Brings many of the user's items back from the trash in one step (task 5.1). An item that cannot come back does not stop the others.
    /// </summary>
    /// <param name="ids">Each id once (the endpoint sees to that).</param>
    public async Task<RestoreManyResponse> RestoreManyAsync(
        Guid ownerId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var assets = await db.Assets
            .AsNoTracking()
            .Where(a => a.OwnerId == ownerId && ids.Contains(a.Id))
            .Select(a => new { a.Id, a.DeletedAtUtc, a.PurgeRequestedAtUtc, a.RelativePath })
            .ToDictionaryAsync(a => a.Id, cancellationToken);

        // First only look. The disk may be slow, so this happens before the database is locked for writing.
        var results = new Dictionary<Guid, RestoreResult>();
        var toRestore = new List<Guid>();
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!assets.TryGetValue(id, out var asset))
            {
                results[id] = RestoreResult.NotFound;
            }
            else if (asset.DeletedAtUtc is null)
            {
                results[id] = RestoreResult.Restored; // not in the trash: nothing to do
            }
            else if (asset.PurgeRequestedAtUtc is not null)
            {
                results[id] = RestoreResult.DeletingForever;
            }
            else if (!OriginalExists(asset.RelativePath, id))
            {
                results[id] = RestoreResult.FileMissing;
            }
            else
            {
                toRestore.Add(id);
            }
        }

        var changed = 0;
        if (toRestore.Count > 0)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            // The same condition as for one item: only if deleting forever has not begun since we looked.
            changed = await db.Assets
                .Where(a => a.OwnerId == ownerId && toRestore.Contains(a.Id)
                    && a.DeletedAtUtc != null && a.PurgeRequestedAtUtc == null)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.DeletedAtUtc, (DateTime?)null), cancellationToken);

            var inTimeline = (await db.Assets
                .Where(a => a.OwnerId == ownerId && toRestore.Contains(a.Id) && a.DeletedAtUtc == null)
                .Select(a => a.Id)
                .ToListAsync(cancellationToken)).ToHashSet();

            await transaction.CommitAsync(cancellationToken);

            foreach (var id in toRestore)
            {
                // Not there: since we looked, deleting it forever has begun, or is even finished (the row is gone).
                results[id] = inTimeline.Contains(id) ? RestoreResult.Restored : RestoreResult.DeletingForever;
            }
        }

        logger.LogInformation("Restored {Count} items from the trash in one request ({Asked} asked)", changed, ids.Count);
        if (changed > 0)
        {
            thumbnailSignal.Notify(); // once for all of them, see RestoreAsync
        }

        return new RestoreManyResponse(
            Restored: ids.Where(id => results[id] == RestoreResult.Restored).ToList(),
            NotRestored: ids.Where(id => results[id] != RestoreResult.Restored)
                .Select(id => new NotRestoredAsset(id, results[id].ToString()))
                .ToList());
    }

    /// <summary>
    /// One page of the user's trash: the item moved there last comes first. Items whose "delete forever" has
    /// begun are not shown (for the user they are gone already).
    /// </summary>
    /// <param name="cursor">
    /// The same "time + id" cursor as the timeline pages. Here the time is when the item was moved to the trash.
    /// </param>
    public async Task<TrashPageResponse> GetPageAsync(
        Guid ownerId, AssetPageCursor? cursor, int pageSize, CancellationToken cancellationToken)
    {
        var trash = db.Assets
            .AsNoTracking()
            .Where(a => a.OwnerId == ownerId && a.DeletedAtUtc != null && a.PurgeRequestedAtUtc == null);

        var totalCount = await trash.CountAsync(cancellationToken);

        var query = trash;
        if (cursor is not null)
        {
            DateTime? lastTime = cursor.TakenAtUtc;
            var lastId = cursor.Id;
            query = query.Where(a => a.DeletedAtUtc < lastTime
                || (a.DeletedAtUtc == lastTime && a.Id.CompareTo(lastId) < 0));
        }

        // One more than a page: if it comes back, there is a next page.
        var assets = await query
            .OrderByDescending(a => a.DeletedAtUtc)
            .ThenByDescending(a => a.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasNextPage = assets.Count > pageSize;
        var page = assets.Take(pageSize).ToList();
        var nextCursor = hasNextPage
            ? new AssetPageCursor(page[^1].DeletedAtUtc!.Value, page[^1].Id).ToText()
            : null;

        var trashDays = options.Value.TrashDays;
        var now = time.GetUtcNow().UtcDateTime;
        var items = page
            .Select(a =>
            {
                var deletedAt = DateTime.SpecifyKind(a.DeletedAtUtc!.Value, DateTimeKind.Utc);
                return new TrashItem(a.ToSummary(fileUrls), deletedAt, TrashRules.DaysLeft(deletedAt, now, trashDays));
            })
            .ToList();

        return new TrashPageResponse(items, nextCursor, totalCount, trashDays);
    }

    private bool OriginalExists(string relativePath, Guid assetId)
    {
        try
        {
            return File.Exists(layout.ToFullPath(relativePath));
        }
        catch (ArgumentException)
        {
            logger.LogWarning("The path of {AssetId} leads outside the storage root", assetId);
            return false;
        }
    }
}
