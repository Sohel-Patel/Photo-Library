using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Admin;

/// <summary>
/// Counts what is in the library (numbers only: never a file name or a path), so a person can check a big backup: how many photos and videos,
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

        // 4. Counts and sizes per account (task 4.6d): numbers only, never a file name or a path. The reason a thumbnail
        //    failed stays in the server's log on the PC.
        var perAccount = await db.Assets
            .GroupBy(a => new { a.OwnerId, a.Type, a.ThumbStatus, InTrash = a.DeletedAtUtc != null })
            .Select(g => new { g.Key.OwnerId, g.Key.Type, g.Key.ThumbStatus, g.Key.InTrash, Count = g.Count(), Bytes = g.Sum(a => a.SizeBytes) })
            .ToListAsync(cancellationToken);
        var fingerprints = await db.DeletedFingerprints
            .GroupBy(f => f.OwnerId)
            .Select(g => new { OwnerId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var adminIds = await (from ur in db.UserRoles
                              join r in db.Roles on ur.RoleId equals r.Id
                              where r.Name == Roles.Admin
                              select ur.UserId).ToListAsync(cancellationToken);
        var users = await db.Users.AsNoTracking().Select(u => new { u.Id, u.UserName }).ToListAsync(cancellationToken);

        // Every member is listed (also with nothing yet). The admin only when it owns something (old data, see AdminLibraryWarning).
        var perUser = users
            .Where(u => !adminIds.Contains(u.Id)
                        || perAccount.Any(a => a.OwnerId == u.Id) || fingerprints.Any(f => f.OwnerId == u.Id))
            .OrderBy(u => u.UserName, StringComparer.OrdinalIgnoreCase)
            .Select(u =>
            {
                var mine = perAccount.Where(a => a.OwnerId == u.Id).ToList();
                return new UserLibraryReport(
                    u.UserName ?? "",
                    Photos: mine.Where(a => !a.InTrash && a.Type == AssetType.Photo).Sum(a => a.Count),
                    Videos: mine.Where(a => !a.InTrash && a.Type == AssetType.Video).Sum(a => a.Count),
                    InTrash: mine.Where(a => a.InTrash).Sum(a => a.Count),
                    Bytes: mine.Sum(a => a.Bytes),
                    ThumbnailsPending: mine.Where(a => a.ThumbStatus == ThumbStatus.Pending).Sum(a => a.Count),
                    ThumbnailsFailed: mine.Where(a => a.ThumbStatus == ThumbStatus.Failed).Sum(a => a.Count),
                    DeletedFingerprints: fingerprints.Where(f => f.OwnerId == u.Id).Sum(f => f.Count));
            })
            .ToList();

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
            PerUser: perUser)
        {
            DeletedFingerprints = fingerprints.Sum(f => f.Count),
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
