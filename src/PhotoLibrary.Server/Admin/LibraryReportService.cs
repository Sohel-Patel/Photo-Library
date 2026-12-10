using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Admin;

/// <summary>
/// Counts what is in the library, so a person can check a big backup: how many photos and videos,
/// their thumbnail status, duplicates, and whether the database and the files on disk agree.
/// It only reads; it never changes a row or a file.
/// </summary>
public sealed class LibraryReportService(PhotoLibraryDbContext db, StorageLayout layout)
{
    /// <summary>Walk all subfolders; skip hidden and system files (like the startup check does).</summary>
    private static readonly EnumerationOptions AllFiles = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
    };

    public async Task<LibraryReportResponse> CreateAsync(CancellationToken cancellationToken)
    {
        // 1. How many assets per type and thumbnail status: one small query.
        var counts = await db.Assets
            .GroupBy(a => new { a.Type, a.ThumbStatus })
            .Select(g => new { g.Key.Type, g.Key.ThumbStatus, Count = g.Count() })
            .ToListAsync(cancellationToken);

        int Count(AssetType type, ThumbStatus status) =>
            counts.Where(c => c.Type == type && c.ThumbStatus == status).Sum(c => c.Count);

        // 2. The same file twice for one user. The unique index should make this impossible,
        //    but this report is here to check exactly such promises.
        var duplicateHashes = await db.Assets
            .GroupBy(a => new { a.OwnerId, a.Sha256 })
            .CountAsync(g => g.Count() > 1, cancellationToken);

        // 3. Do the database and the disk agree? Only names are compared; no file is opened.
        //    Upper and lower case count as the same name, like in the startup check.
        var rowPaths = await db.Assets.Select(a => a.RelativePath).ToListAsync(cancellationToken);
        var rowSet = new HashSet<string>(rowPaths, StringComparer.OrdinalIgnoreCase);
        var diskSet = FindLibraryFiles(cancellationToken);

        // 4. The failed ones, with the reason.
        var failed = await db.Assets
            .Where(a => a.ThumbStatus == ThumbStatus.Failed)
            .OrderBy(a => a.UploadedAtUtc)
            .Select(a => new FailedAsset(a.Id, a.OriginalFileName, a.RelativePath, a.ThumbError))
            .ToListAsync(cancellationToken);

        // 5. How many fingerprints of items deleted forever are remembered, per user (a count only, task 3.6b).
        var perUser = await (from f in db.DeletedFingerprints
                             join u in db.Users on f.OwnerId equals u.Id
                             group f by u.UserName into g
                             orderby g.Key
                             select new UserFingerprintCount(g.Key!, g.Count()))
            .ToListAsync(cancellationToken);

        return new LibraryReportResponse(
            Assets: rowPaths.Count,
            Photos: counts.Where(c => c.Type == AssetType.Photo).Sum(c => c.Count),
            PhotosReady: Count(AssetType.Photo, ThumbStatus.Ready),
            PhotosPending: Count(AssetType.Photo, ThumbStatus.Pending),
            PhotosFailed: Count(AssetType.Photo, ThumbStatus.Failed),
            Videos: counts.Where(c => c.Type == AssetType.Video).Sum(c => c.Count),
            VideosReady: Count(AssetType.Video, ThumbStatus.Ready),
            VideosPending: Count(AssetType.Video, ThumbStatus.Pending),
            VideosFailed: Count(AssetType.Video, ThumbStatus.Failed),
            DuplicateHashes: duplicateHashes,
            FilesInLibrary: diskSet.Count,
            RowsWithoutFile: rowSet.Count(path => !diskSet.Contains(path)),
            FilesWithoutRow: diskSet.Count(path => !rowSet.Contains(path)),
            Failed: failed)
        {
            DeletedFingerprints = perUser.Sum(u => u.Count),
            DeletedFingerprintsPerUser = perUser,
        };
    }

    /// <summary>The paths of all files in library/, in the form saved in the database ("library/...").</summary>
    private HashSet<string> FindLibraryFiles(CancellationToken cancellationToken)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fullPath in Directory.EnumerateFiles(layout.Library, "*", AllFiles))
        {
            cancellationToken.ThrowIfCancellationRequested();
            paths.Add(layout.ToRelativePath(fullPath));
        }

        return paths;
    }
}
