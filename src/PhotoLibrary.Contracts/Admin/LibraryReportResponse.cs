namespace PhotoLibrary.Contracts.Admin;

/// <summary>
/// Answer of <c>GET /api/v1/admin/library-report</c> (admins only): a health check of the whole library,
/// for all users together. Used to check a big test backup (the Phase 1 gate). Since task 4.6d it holds only
/// numbers: no file name, no path, no id of a photo (the admin can never see anybody's photos).
/// </summary>
/// <param name="Assets">All rows in the database: photos + videos.</param>
/// <param name="DuplicateHashes">How many files a user has more than once (same SHA-256). Must be 0.</param>
/// <param name="FilesInLibrary">Files found on disk in library/.</param>
/// <param name="RowsWithoutFile">Rows whose file is not on disk. Must be 0.</param>
/// <param name="FilesWithoutRow">Files in library/ that no row points to. Should be 0 (the startup check adopts them).</param>
/// <param name="PerUser">Counts and sizes per account (users with nothing and no member role are left out).</param>
public sealed record LibraryReportResponse(
    int Assets,
    int Photos,
    int PhotosReady,
    int PhotosPending,
    int PhotosFailed,
    int Videos,
    int VideosReady,
    int VideosPending,
    int VideosFailed,
    int DuplicateHashes,
    int FilesInLibrary,
    int RowsWithoutFile,
    int FilesWithoutRow,
    IReadOnlyList<UserLibraryReport> PerUser)
{
    /// <summary>
    /// How many fingerprints of items deleted forever the server remembers, for all users (task 3.6b). Only a count:
    /// the fingerprints themselves are never listed. Not an error and not part of "Assets".
    /// </summary>
    public int DeletedFingerprints { get; init; }
}

/// <summary>What one account has: numbers only.</summary>
/// <param name="Photos">Photos in the timeline (not in the trash).</param>
/// <param name="Videos">Videos in the timeline (not in the trash).</param>
/// <param name="InTrash">Photos and videos in the trash.</param>
/// <param name="Bytes">Size of all originals, the trash included (the same sum the storage limit counts).</param>
/// <param name="ThumbnailsPending">Items whose thumbnails are not made yet.</param>
/// <param name="ThumbnailsFailed">Items whose thumbnails failed (the reason is in the server's log, not here).</param>
/// <param name="DeletedFingerprints">Fingerprints of items deleted forever that the server remembers for this account.</param>
public sealed record UserLibraryReport(
    string UserName,
    int Photos,
    int Videos,
    int InTrash,
    long Bytes,
    int ThumbnailsPending,
    int ThumbnailsFailed,
    int DeletedFingerprints);
