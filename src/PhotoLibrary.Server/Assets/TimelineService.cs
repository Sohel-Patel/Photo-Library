using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Timeline;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Assets;

/// <summary>
/// Reads the timeline of one user: which months have photos, and (later) the photos of one month.
/// Photos in the trash are never part of the timeline.
/// </summary>
public sealed class TimelineService(PhotoLibraryDbContext db)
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
            .Select(m => new TimelineBucket(FormatMonth(m.Year, m.Month), m.Count))
            .ToList();
    }

    /// <summary>For example 2026 and 3 become "2026-03".</summary>
    private static string FormatMonth(int year, int month) =>
        new DateTime(year, month, 1).ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
