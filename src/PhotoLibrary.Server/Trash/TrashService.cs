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
/// <c>TrashPurger</c>'s job. Each change here is ONE database UPDATE of one row, so a power cut leaves
/// either the old state or the new one, never something in between. No file is touched here.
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

        // "Only if deleting forever has not begun": the purge sets its note with one UPDATE too, and SQLite
        // runs writes one after the other. So if both happen at the same moment, exactly one of them wins.
        var changed = await db.Assets
            .Where(a => a.Id == assetId && a.OwnerId == ownerId
                && a.DeletedAtUtc != null && a.PurgeRequestedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.DeletedAtUtc, (DateTime?)null), cancellationToken);

        if (changed == 0)
        {
            // Something changed between our read and our write: the purge won, or someone else restored it.
            var purging = await db.Assets.AnyAsync(
                a => a.Id == assetId && a.PurgeRequestedAtUtc != null, cancellationToken);
            return purging ? RestoreResult.DeletingForever : RestoreResult.Restored;
        }

        logger.LogInformation("Restored {AssetId} from the trash", assetId);

        // The thumbnail job skips the trash. A photo that was still waiting for its thumbnails gets them now.
        thumbnailSignal.Notify();
        return RestoreResult.Restored;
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
