using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Timeline;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Assets;

/// <summary>
/// Reads the timeline of one user: which months have photos, and the photos of one month, page by page.
/// Photos in the trash are never part of the timeline.
/// </summary>
public sealed class TimelineService(PhotoLibraryDbContext db, FileUrlService fileUrls)
{
    /// <summary>
    /// Counts the user's photos and videos per local month, newest month first.
    /// </summary>
    public async Task<IReadOnlyList<TimelineBucket>> GetBucketsAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        // The database does the counting (GROUP BY), so only one small row per month comes back,
        // not one row per photo. The (OwnerId, DeletedAtUtc, TakenAtLocal) index makes this fast.
        var months = await db.Assets
            .AsNoTracking()
            .Where(a => a.OwnerId == ownerId && a.DeletedAtUtc == null)
            .GroupBy(a => new { a.TakenAtLocal.Year, a.TakenAtLocal.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
            .OrderByDescending(m => m.Year)
            .ThenByDescending(m => m.Month)
            .ToListAsync(cancellationToken);

        return months
            .Select(m => new TimelineBucket(new TimelineMonth(m.Year, m.Month).ToString(), m.Count))
            .ToList();
    }

    /// <summary>
    /// One page of the user's photos and videos in one local month: newest first, at most
    /// <paramref name="pageSize"/>. With a <paramref name="cursor"/>, the page starts right after that photo.
    /// </summary>
    public async Task<AssetPageResponse> GetPageAsync(
        Guid ownerId, TimelineMonth month, AssetPageCursor? cursor, int pageSize, CancellationToken cancellationToken)
    {
        var start = month.Start;
        var end = month.End;
        var query = db.Assets
            .AsNoTracking()
            .Where(a => a.OwnerId == ownerId
                && a.DeletedAtUtc == null
                && a.TakenAtLocal >= start
                && a.TakenAtLocal < end);

        if (cursor is not null)
        {
            // "After the last photo" in newest-first order: an older time, or the same time and a smaller id.
            // The sort below uses the same two columns, so no photo is skipped or shown twice.
            var lastTime = cursor.TakenAtUtc;
            var lastId = cursor.Id;
            query = query.Where(a => a.TakenAtUtc < lastTime
                || (a.TakenAtUtc == lastTime && a.Id.CompareTo(lastId) < 0));
        }

        // Ask for one photo more than a page. We do not send it; it only tells us that a next page exists.
        var assets = await query
            .OrderByDescending(a => a.TakenAtUtc)
            .ThenByDescending(a => a.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasNextPage = assets.Count > pageSize;
        var page = assets.Take(pageSize).ToList();
        var nextCursor = hasNextPage
            ? new AssetPageCursor(page[^1].TakenAtUtc, page[^1].Id).ToText()
            : null;

        return new AssetPageResponse(page.Select(a => a.ToSummary(fileUrls)).ToList(), nextCursor);
    }
}
