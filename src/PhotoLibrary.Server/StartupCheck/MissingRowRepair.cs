using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.StartupCheck;

/// <summary>How many library files without a row were adopted, deleted, left alone, or gave a problem.</summary>
public sealed record MissingRowResult(int Adopted, int Deleted, int LeftAlone, int Problems);

/// <summary>
/// Part (b) of the startup check: files in library/ that no database row points to. A sudden stop
/// between "move into library" and "save row" leaves such a file. For each one:
/// <list type="bullet">
/// <item>The owner already has a photo with the same hash, and that photo's file is there: this file is
/// a second copy, so it is deleted.</item>
/// <item>Otherwise the file is adopted: a new row is made for it, where it is (it is not moved or renamed),
/// with ThumbStatus Pending, so the thumbnail job makes its thumbnails.</item>
/// <item>A file the server did not make (another path shape, unknown user folder, not a photo or video)
/// is left alone. We never delete what we do not understand.</item>
/// </list>
/// A file whose path has a row is never opened, changed or deleted.
/// </summary>
/// <remarks>
/// Fast on a big library: one query reads only the paths of all rows, and one walk over library/ reads
/// only file names. Only files without a row are opened (normally none).
/// </remarks>
public sealed class MissingRowRepair(
    StorageLayout layout,
    TakenDateReader dateReader,
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    ILogger<MissingRowRepair> logger)
{
    private enum FileAction { Adopted, Deleted, LeftAlone, Problem }

    /// <summary>Walk all subfolders; skip hidden and system files (for example Thumbs.db, desktop.ini).</summary>
    private static readonly EnumerationOptions AllFiles = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
    };

    public async Task<MissingRowResult> RepairAllAsync(CancellationToken cancellationToken)
    {
        var (userFolders, savedPaths) = await LoadFromDatabaseAsync(cancellationToken);
        var filesWithoutRow = FindFilesWithoutRow(savedPaths, cancellationToken);

        int adopted = 0, deleted = 0, leftAlone = 0, problems = 0;
        foreach (var fullPath in filesWithoutRow)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // One problem file must not stop the others, so each one has its own try/catch.
            FileAction action;
            try
            {
                action = await RepairFileAsync(fullPath, userFolders, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Startup check: could not handle {File}. It is left as it is; the other files go on", fullPath);
                action = FileAction.Problem;
            }

            switch (action)
            {
                case FileAction.Adopted: adopted++; break;
                case FileAction.Deleted: deleted++; break;
                case FileAction.LeftAlone: leftAlone++; break;
                default: problems++; break;
            }
        }

        return new MissingRowResult(adopted, deleted, leftAlone, problems);
    }

    /// <summary>
    /// Reads, in one go: which user folder belongs to which user, and the paths of all rows
    /// (photos in the trash too: their files are still in the library).
    /// </summary>
    private async Task<(Dictionary<string, Guid?> UserFolders, HashSet<string> SavedPaths)> LoadFromDatabaseAsync(
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();

        // Upper and lower case count as the same name, like in LibraryPathBuilder (Windows works that way).
        var userFolders = new Dictionary<string, Guid?>(StringComparer.OrdinalIgnoreCase);
        var users = await db.Users.AsNoTracking().Select(u => new { u.Id, u.UserName }).ToListAsync(cancellationToken);
        foreach (var user in users)
        {
            string folder;
            try
            {
                folder = SafeName.ToFolderName(user.UserName ?? "");
            }
            catch (ArgumentException)
            {
                continue; // the name cannot be a folder name, so this user has no library folder
            }

            // Two users whose names give the same folder name: we cannot know whose files these are. (null = unclear)
            userFolders[folder] = userFolders.ContainsKey(folder) ? null : user.Id;
        }

        var paths = await db.Assets.AsNoTracking().Select(a => a.RelativePath).ToListAsync(cancellationToken);
        return (userFolders, new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Walks library/ and keeps only files whose path has no row. Only names are read here, no file is opened.
    /// Read into a list first, because we may delete files afterwards.
    /// </summary>
    private List<string> FindFilesWithoutRow(HashSet<string> savedPaths, CancellationToken cancellationToken)
    {
        var result = new List<string>();
        foreach (var fullPath in Directory.EnumerateFiles(layout.Library, "*", AllFiles))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!savedPaths.Contains(layout.ToRelativePath(fullPath)))
            {
                result.Add(fullPath);
            }
        }

        return result;
    }

    private async Task<FileAction> RepairFileAsync(
        string fullPath, Dictionary<string, Guid?> userFolders, CancellationToken cancellationToken)
    {
        var relativePath = layout.ToRelativePath(fullPath);

        // 1. Is this a file the server could have made? If not, it is not ours to change.
        if (!LibraryRelativePath.TryParse(relativePath, out var parts))
        {
            logger.LogDebug("Startup check: {RelativePath} is not in a library/<user>/<yyyy>/<MM>/ folder and is left alone", relativePath);
            return FileAction.LeftAlone;
        }

        if (!userFolders.TryGetValue(parts.UserFolder, out var foundOwner) || foundOwner is not { } ownerId)
        {
            logger.LogDebug("Startup check: {RelativePath} is in an unknown user folder and is left alone", relativePath);
            return FileAction.LeftAlone;
        }

        var mediaType = await MediaTypeDetector.DetectAsync(fullPath, cancellationToken);
        if (mediaType is null)
        {
            logger.LogDebug("Startup check: {RelativePath} is not a supported photo or video and is left alone", relativePath);
            return FileAction.LeftAlone;
        }

        // 2. Does the owner already have this file?
        var hash = await Sha256Hash.ComputeAsync(fullPath, cancellationToken);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();

        var savedPath = await db.Assets.AsNoTracking()
            .Where(a => a.OwnerId == ownerId && a.Sha256 == hash)
            .Select(a => a.RelativePath)
            .FirstOrDefaultAsync(cancellationToken);

        if (savedPath is not null)
        {
            return DeleteExtraCopy(fullPath, relativePath, savedPath);
        }

        // 3. No: adopt it.
        return await AdoptAsync(db, fullPath, relativePath, parts, ownerId, mediaType, hash, cancellationToken);
    }

    /// <summary>
    /// The owner already has this photo. This file is a second copy and is deleted, but only if the saved
    /// photo's own file is really there: if it is missing, this copy may be the only one, so we keep it.
    /// </summary>
    private FileAction DeleteExtraCopy(string fullPath, string relativePath, string savedPath)
    {
        var savedFullPath = layout.ToFullPath(savedPath);

        if (!File.Exists(savedFullPath))
        {
            logger.LogWarning(
                "Startup check: {RelativePath} is the same photo as {SavedPath}, but that file is missing. This copy is kept",
                relativePath, savedPath);
            return FileAction.Problem;
        }

        File.Delete(fullPath);
        logger.LogInformation(
            "Startup check: deleted {RelativePath}, an extra copy of {SavedPath} with no database row",
            relativePath, savedPath);
        return FileAction.Deleted;
    }

    /// <summary>Makes the missing row. The file stays where it is: it is not moved, renamed or changed.</summary>
    private async Task<FileAction> AdoptAsync(
        PhotoLibraryDbContext db,
        string fullPath,
        string relativePath,
        LibraryRelativePath parts,
        Guid ownerId,
        MediaType mediaType,
        string hash,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var (dateHint, isGuess) = FolderMonthDate(fullPath, parts);
        var takenAt = dateReader.Read(fullPath, dateHint, now, cancellationToken);

        // The reader calls every date it got from us "FileDate". When that date was our guess (the 15th),
        // mark it as an estimate, so we always know it is not a real date.
        if (isGuess && takenAt.Source == DateSource.FileDate)
        {
            takenAt = takenAt with { Source = DateSource.FolderMonth };
        }

        var asset = new Asset
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Sha256 = hash,
            OriginalFileName = parts.FileName,
            RelativePath = relativePath,
            Type = mediaType.Type,
            MimeType = mediaType.MimeType,
            SizeBytes = new FileInfo(fullPath).Length,
            TakenAtUtc = takenAt.Utc,
            TakenAtLocal = takenAt.Local,
            TakenAtSource = takenAt.Source,
            ThumbStatus = ThumbStatus.Pending, // the thumbnail job starts after the check and makes them
            UploadedAtUtc = now,
        };

        db.Assets.Add(asset);

        // The file was put here on purpose and is really there, so it is adopted even if the owner once deleted
        // this photo forever. The photo is back in the library, so its fingerprint goes in the SAME save (task 3.6).
        var fingerprint = await db.DeletedFingerprints
            .FirstOrDefaultAsync(f => f.OwnerId == ownerId && f.Sha256 == hash, cancellationToken);
        if (fingerprint is not null)
        {
            db.DeletedFingerprints.Remove(fingerprint);
            logger.LogInformation(
                "Startup check: {RelativePath} was deleted forever before; it is back in the library, so it is not remembered as deleted any more",
                relativePath);
        }

        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Startup check: adopted {RelativePath}, which had no database row ({SizeBytes} bytes, taken {TakenAtLocal:yyyy-MM-dd HH:mm}, date from {DateSource})",
            relativePath, asset.SizeBytes, takenAt.Local, takenAt.Source);
        return FileAction.Adopted;
    }

    /// <summary>
    /// The date to use when the file itself has no date inside (no EXIF). When it was uploaded, the phone's
    /// modified date chose the month folder, but that date is not kept anywhere. So: the file's modified date
    /// on disk if it is in the folder's month, otherwise the middle of the folder's month. Either way the photo
    /// shows up in the same month in the timeline as its folder on disk.
    /// </summary>
    /// <returns>The date, and whether it is our guess (the 15th) rather than the file's modified date.</returns>
    /// <remarks>The 15th at 12:00 UTC is in the same month in every time zone (they are at most 14 hours apart).</remarks>
    private static (DateTime Date, bool IsGuess) FolderMonthDate(string fullPath, LibraryRelativePath parts)
    {
        var modifiedUtc = File.GetLastWriteTimeUtc(fullPath);
        return modifiedUtc.Year == parts.Year && modifiedUtc.Month == parts.Month
            ? (modifiedUtc, false)
            : (new DateTime(parts.Year, parts.Month, 15, 12, 0, 0, DateTimeKind.Utc), true);
    }
}
