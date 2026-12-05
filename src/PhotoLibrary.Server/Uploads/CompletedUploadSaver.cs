using tusdotnet.Interfaces;

namespace PhotoLibrary.Server.Uploads;

/// <summary>What happened to a finished upload.</summary>
/// <param name="Outcome">The ingest outcome, or null if the upload could not be saved because of an error.</param>
/// <param name="KeptInUploadsTmp">True if the file is still in uploads/tmp, because the server is shutting down.</param>
public sealed record CompletedUploadResult(IngestOutcome? Outcome, bool KeptInUploadsTmp);

/// <summary>
/// Saves one finished upload from uploads/tmp, and then removes it from uploads/tmp.
/// <para>
/// Used in two places, so both follow exactly the same rules:
/// <list type="bullet">
/// <item>right after the last byte of an upload arrives (<see cref="UploadSetup"/>),</item>
/// <item>by the startup check, for finished uploads that were left in uploads/tmp by a sudden stop.</item>
/// </list>
/// </para>
/// <para>
/// The upload is removed from uploads/tmp when it was saved (the file has moved), when it was refused,
/// and after an unexpected error. One exception: when <c>stopping</c> is cancelled (the server is shutting
/// down), the finished file is kept, so the next start can save it. Stopping only happens before the file
/// is moved, so the file is always still complete in uploads/tmp.
/// </para>
/// </summary>
public sealed class CompletedUploadSaver(UploadIngestService ingest, ILogger<CompletedUploadSaver> logger)
{
    /// <param name="store">The tus store of uploads/tmp.</param>
    /// <param name="uploadId">The tus upload id.</param>
    /// <param name="deviceId">The phone it came from, if known.</param>
    /// <param name="stopping">Cancelled when the server shuts down. Not a request's token: if the phone
    /// disconnects right after the last byte, the file is complete and we still want to save it.</param>
    public async Task<CompletedUploadResult> SaveAsync(
        ITusStore store, string uploadId, Guid? deviceId, CancellationToken stopping)
    {
        IngestOutcome? outcome = null;
        var keepUpload = false;

        try
        {
            var file = await ((ITusReadableStore)store).GetFileAsync(uploadId, stopping)
                       ?? throw new FileNotFoundException($"Upload {uploadId} is not in uploads/tmp.");
            var metadata = await file.GetMetadataAsync(stopping);

            // Both were checked when the upload started, so they only fail if something is very wrong.
            if (!UploadFileId.TryGetOwner(uploadId, out var ownerId)
                || !UploadMetadata.TryParse(metadata, out var upload, out _))
            {
                logger.LogError("Upload {UploadId} has a bad owner or metadata and is thrown away", uploadId);
                return new CompletedUploadResult(null, KeptInUploadsTmp: false);
            }

            var result = await ingest.IngestAsync(uploadId, ownerId, deviceId, upload, stopping);
            outcome = result.Outcome;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // A normal stop, not an error.
            keepUpload = true;
            logger.LogInformation(
                "Saving upload {UploadId} stopped because the server is shutting down. The finished file stays in uploads/tmp",
                uploadId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Upload {UploadId} could not be saved and is thrown away", uploadId);
        }
        finally
        {
            if (!keepUpload)
            {
                // Removes what is left in uploads/tmp: the data file (if it was not moved) and tusdotnet's
                // small extra files (metadata, length, expiry).
                await ((ITusTerminationStore)store).DeleteFileAsync(uploadId, CancellationToken.None);
            }
        }

        return new CompletedUploadResult(outcome, keepUpload);
    }
}
