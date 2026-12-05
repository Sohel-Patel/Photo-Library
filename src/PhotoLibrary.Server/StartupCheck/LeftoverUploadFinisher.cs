using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Uploads;
using tusdotnet.Interfaces;

namespace PhotoLibrary.Server.StartupCheck;

/// <summary>How many leftover uploads were saved, thrown away, or could not be handled.</summary>
public sealed record LeftoverUploadResult(int Saved, int ThrownAway, int Problems);

/// <summary>
/// Part (a) of the startup check: finished uploads that a sudden stop left in uploads/tmp
/// (for example, the laptop was switched off while the server saved a photo).
/// <para>
/// Each one is saved the normal way, with <see cref="CompletedUploadSaver"/>: check the hash and the type,
/// read the date, move it into library/, save the row, then remove it from uploads/tmp.
/// </para>
/// <para>
/// Unfinished uploads are left alone: the phone can still continue them, and
/// <see cref="UploadCleanup"/> deletes them when they expire.
/// </para>
/// </summary>
public sealed class LeftoverUploadFinisher(
    StorageLayout layout,
    IServiceScopeFactory scopeFactory,
    ILogger<LeftoverUploadFinisher> logger)
{
    public async Task<LeftoverUploadResult> FinishAllAsync(CancellationToken cancellationToken)
    {
        // No user is logged in here, so this store can read and delete uploads, but not create them.
        var store = UploadStore.Open(layout.UploadsTmp, ownerId: null);
        int saved = 0, thrownAway = 0, problems = 0;

        foreach (var uploadId in FindUploadIds())
        {
            cancellationToken.ThrowIfCancellationRequested();

            // One broken upload must not stop the others, so each one has its own try/catch.
            try
            {
                if (!await IsFinishedAsync(store, uploadId, cancellationToken))
                {
                    logger.LogDebug("Startup check: upload {UploadId} is not finished and is left in uploads/tmp", uploadId);
                    continue;
                }

                // A new scope (and so a new database context) for each upload: a problem with one
                // upload cannot leave anything behind that disturbs the next one.
                await using var scope = scopeFactory.CreateAsyncScope();
                var saver = scope.ServiceProvider.GetRequiredService<CompletedUploadSaver>();

                // The phone's device id is not known here (it is only in the phone's login token),
                // so these photos are saved without a source device.
                var result = await saver.SaveAsync(store, uploadId, deviceId: null, cancellationToken);

                switch (result)
                {
                    case { KeptInUploadsTmp: true }:
                        break; // the server is shutting down; the next start tries again
                    case { Outcome: IngestOutcome.Saved }:
                        saved++;
                        logger.LogInformation("Startup check: saved upload {UploadId} that was left in uploads/tmp", uploadId);
                        break;
                    case { Outcome: { } outcome }:
                        thrownAway++;
                        logger.LogInformation(
                            "Startup check: upload {UploadId} that was left in uploads/tmp was not saved ({Outcome}) and is thrown away",
                            uploadId, outcome);
                        break;
                    default:
                        problems++; // the saver has already logged the error
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problems++;
                logger.LogWarning(ex, "Startup check: could not handle upload {UploadId}. The other uploads go on", uploadId);
            }
        }

        return new LeftoverUploadResult(saved, thrownAway, problems);
    }

    /// <summary>
    /// The upload ids in uploads/tmp. tusdotnet keeps the data in a file named like the id, plus small
    /// extra files (id.metadata, id.uploadlength, ...); those names are not valid ids, so they are skipped.
    /// Read into a list first, because we delete files while we go through them.
    /// </summary>
    private List<string> FindUploadIds() =>
        Directory.EnumerateFiles(layout.UploadsTmp)
            .Select(Path.GetFileName)
            .Where(UploadFileId.IsValid)
            .Select(id => id!)
            .ToList();

    /// <summary>Finished = every byte the phone announced has arrived.</summary>
    private static async Task<bool> IsFinishedAsync(ITusStore store, string uploadId, CancellationToken cancellationToken)
    {
        var length = await store.GetUploadLengthAsync(uploadId, cancellationToken);
        var offset = await store.GetUploadOffsetAsync(uploadId, cancellationToken);
        return length is not null && offset == length;
    }
}
