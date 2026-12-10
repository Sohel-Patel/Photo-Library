using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Assets;
using PhotoLibrary.Server.Thumbnails;

namespace PhotoLibrary.Server.Uploads;

/// <summary>What happened to a finished upload.</summary>
public enum IngestOutcome
{
    /// <summary>The file is in the library and the database row is saved.</summary>
    Saved,

    /// <summary>The bytes do not match the hash the phone sent (the file was damaged on the way).</summary>
    HashMismatch,

    /// <summary>The file is not a photo or video type we support.</summary>
    UnsupportedType,

    /// <summary>The user already has this file (for example, uploaded twice at the same time).</summary>
    Duplicate,

    /// <summary>The user deleted this exact file forever on the server, so it is not saved again (task 3.6).</summary>
    DeletedForever,

    /// <summary>A limit was reached while the file was uploading (quota, server limit or disk).</summary>
    LimitReached,
}

/// <summary>The outcome, and the new asset's id when it was saved.</summary>
public sealed record IngestResult(IngestOutcome Outcome, Guid? AssetId = null);

/// <summary>
/// Turns a finished upload in uploads/tmp into a library photo:
/// check hash, check type, check again for duplicate and limits, read the date taken,
/// move the file to library/&lt;user&gt;/&lt;yyyy&gt;/&lt;MM&gt;/, and save the Asset row.
/// The original bytes are never changed: the file is only moved.
/// </summary>
/// <remarks>
/// This class never deletes the upload in uploads/tmp; the caller decides what to do with it.
/// <para>
/// Cancellation can only stop the work BEFORE the file is moved. Then the method throws
/// OperationCanceledException, nothing is saved, and the file is still complete in uploads/tmp.
/// After the move, the row is always saved.
/// </para>
/// </remarks>
public sealed class UploadIngestService(
    PhotoLibraryDbContext db,
    StorageLayout layout,
    LibraryPathBuilder pathBuilder,
    TakenDateReader dateReader,
    AssetCheckService assetCheck,
    UploadLimitService limits,
    ThumbnailSignal thumbnailSignal,
    TimeProvider time,
    ILogger<UploadIngestService> logger)
{
    /// <summary>How often we try a new file name if another upload took the name at the same moment.</summary>
    private const int MaxMoveAttempts = 5;

    /// <param name="uploadId">The tus upload id. Its form is already checked, so it is safe as a file name.</param>
    /// <param name="ownerId">The user who uploaded the file.</param>
    /// <param name="deviceId">The phone it came from, if known.</param>
    /// <param name="metadata">What the phone sent when the upload started.</param>
    public async Task<IngestResult> IngestAsync(
        string uploadId,
        Guid ownerId,
        Guid? deviceId,
        UploadMetadata metadata,
        CancellationToken cancellationToken)
    {
        if (!UploadFileId.IsValid(uploadId))
        {
            throw new ArgumentException($"'{uploadId}' is not a valid upload id.", nameof(uploadId));
        }

        var tempPath = Path.Combine(layout.UploadsTmp, uploadId);
        var sizeBytes = new FileInfo(tempPath).Length;

        // 1. Are these the bytes the phone meant to send?
        var hash = await Sha256Hash.ComputeAsync(tempPath, cancellationToken);
        if (hash != metadata.Sha256)
        {
            logger.LogWarning("Upload {UploadId} refused: hash {Actual} does not match {Expected}", uploadId, hash, metadata.Sha256);
            return new IngestResult(IngestOutcome.HashMismatch);
        }

        // 2. Is it really a photo or video? We look at the bytes, not the name.
        var mediaType = await MediaTypeDetector.DetectAsync(tempPath, cancellationToken);
        if (mediaType is null)
        {
            logger.LogWarning("Upload {UploadId} refused: '{FileName}' is not a supported photo or video", uploadId, metadata.FileName);
            return new IngestResult(IngestOutcome.UnsupportedType);
        }

        // 3. Things may have changed while the file was uploading: check duplicate and limits again.
        var check = await assetCheck.CheckAsync(ownerId, [hash], cancellationToken);
        if (check.DeletedOnServer.Count > 0)
        {
            // Nothing is saved; the caller removes the temp file, like for a duplicate.
            logger.LogInformation("Upload {UploadId} not saved: the user deleted this file forever on the server", uploadId);
            return new IngestResult(IngestOutcome.DeletedForever);
        }

        if (check.Missing.Count == 0)
        {
            logger.LogInformation("Upload {UploadId} not saved: the user already has this file", uploadId);
            return new IngestResult(IngestOutcome.Duplicate);
        }

        var (allowed, reason) = await limits.CheckAsync(ownerId, sizeBytes, cancellationToken);
        if (!allowed)
        {
            logger.LogWarning("Upload {UploadId} refused: {Reason}", uploadId, reason);
            return new IngestResult(IngestOutcome.LimitReached);
        }

        // 4. When was it taken? This decides the month folder.
        var uploadedAtUtc = time.GetUtcNow().UtcDateTime;
        var takenAt = dateReader.Read(tempPath, metadata.LastModifiedUtc, uploadedAtUtc, cancellationToken);

        var userName = await db.Users
            .Where(u => u.Id == ownerId)
            .Select(u => u.UserName)
            .SingleAsync(cancellationToken)
            ?? throw new InvalidOperationException($"User {ownerId} has no user name.");

        // 5. Move the file into the library.
        var target = MoveIntoLibrary(tempPath, userName, takenAt.Local, metadata.FileName, cancellationToken);

        // 6. Save the row. From here on we do not stop for cancellation: the file is already
        //    in the library, and a file without a row would be invisible and hard to find.
        var asset = new Asset
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Sha256 = hash,
            OriginalFileName = metadata.FileName,
            RelativePath = target.RelativePath,
            Type = mediaType.Type,
            MimeType = mediaType.MimeType,
            SizeBytes = sizeBytes,
            TakenAtUtc = takenAt.Utc,
            TakenAtLocal = takenAt.Local,
            TakenAtSource = takenAt.Source,
            ThumbStatus = ThumbStatus.Pending,
            SourceDeviceId = deviceId,
            UploadedAtUtc = uploadedAtUtc,
        };
        db.Assets.Add(asset);

        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException)
        {
            // Most likely the same photo was saved a moment ago by another upload (the unique
            // (OwnerId, Sha256) index refused this row). Take our copy out of the library again.
            File.Delete(target.FullPath);
            db.Entry(asset).State = EntityState.Detached;

            var again = await assetCheck.CheckAsync(ownerId, [hash], CancellationToken.None);
            if (again.DeletedOnServer.Count > 0)
            {
                logger.LogInformation("Upload {UploadId} not saved: the user deleted this file forever at the same moment", uploadId);
                return new IngestResult(IngestOutcome.DeletedForever);
            }

            if (again.Missing.Count == 0)
            {
                logger.LogInformation("Upload {UploadId} not saved: the same file was saved at the same moment", uploadId);
                return new IngestResult(IngestOutcome.Duplicate);
            }

            throw; // a real database problem
        }

        logger.LogInformation(
            "Saved {FileName} as {RelativePath} ({SizeBytes} bytes, taken {TakenAtLocal:yyyy-MM-dd HH:mm}, date from {DateSource})",
            metadata.FileName, target.RelativePath, sizeBytes, takenAt.Local, takenAt.Source);

        // 7. Wake the thumbnail job, so the new photo gets its thumbnails now (the row says Pending).
        thumbnailSignal.Notify();

        return new IngestResult(IngestOutcome.Saved, asset.Id);
    }

    /// <summary>
    /// Moves the file to a free name in the right month folder. The move never overwrites: if another
    /// upload took the same name a moment ago, we ask for a new free name and try again.
    /// uploads/tmp and library/ are both inside the storage root, so the move is a quick rename
    /// on the same disk, not a copy.
    /// </summary>
    private LibraryFilePath MoveIntoLibrary(
        string tempPath, string userName, DateTime takenAtLocal, string clientFileName, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var target = pathBuilder.GetAvailableFilePath(userName, takenAtLocal, clientFileName, cancellationToken);
            Directory.CreateDirectory(Path.GetDirectoryName(target.FullPath)!);

            try
            {
                File.Move(tempPath, target.FullPath, overwrite: false);
                return target;
            }
            catch (IOException) when (File.Exists(target.FullPath) && attempt < MaxMoveAttempts)
            {
                // The name was taken between "find a free name" and "move". Try again.
            }
        }
    }
}
