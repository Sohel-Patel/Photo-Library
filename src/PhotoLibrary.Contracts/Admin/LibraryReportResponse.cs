namespace PhotoLibrary.Contracts.Admin;

/// <summary>
/// Answer of <c>GET /api/v1/admin/library-report</c> (admins only): a health check of the whole library,
/// for all users together. Used to check a big test backup (the Phase 1 gate).
/// </summary>
/// <param name="Assets">All rows in the database: photos + videos.</param>
/// <param name="DuplicateHashes">How many files a user has more than once (same SHA-256). Must be 0.</param>
/// <param name="FilesInLibrary">Files found on disk in library/.</param>
/// <param name="RowsWithoutFile">Rows whose file is not on disk. Must be 0.</param>
/// <param name="FilesWithoutRow">Files in library/ that no row points to. Should be 0 (the startup check adopts them).</param>
/// <param name="Failed">Every asset whose thumbnails failed, with the reason.</param>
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
    IReadOnlyList<FailedAsset> Failed);

/// <summary>An asset without thumbnails, and why.</summary>
/// <param name="RelativePath">Where the original is, inside the storage root.</param>
/// <param name="Reason">The error from the thumbnail job. Null for rows that failed before reasons were saved.</param>
public sealed record FailedAsset(Guid Id, string OriginalFileName, string RelativePath, string? Reason);
