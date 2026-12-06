using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Thumbnails;

/// <summary>How one batch went.</summary>
/// <param name="Ready">Photos that now have both thumbnails.</param>
/// <param name="Failed">Photos that can never get thumbnails (the file is broken or missing).</param>
/// <param name="TryAgainLater">Photos that hit a problem that may go away (for example, disk full). They stay Pending.</param>
public sealed record ThumbnailBatchResult(int Ready, int Failed, int TryAgainLater)
{
    /// <summary>How many photos the batch looked at. 0 means: no photo is waiting.</summary>
    public int Total => Ready + Failed + TryAgainLater;

    /// <summary>Both results added together.</summary>
    public ThumbnailBatchResult Plus(ThumbnailBatchResult other) =>
        new(Ready + other.Ready, Failed + other.Failed, TryAgainLater + other.TryAgainLater);
}

/// <summary>
/// Makes thumbnails for one batch of waiting photos (ThumbStatus = Pending) and saves the result.
/// The database is the queue: a photo is waiting as long as its row says Pending. So nothing is lost
/// when the server stops in the middle; the photo is simply done after the next start.
/// </summary>
public sealed class ThumbnailService(
    PhotoLibraryDbContext db,
    StorageLayout layout,
    ThumbnailPaths paths,
    ThumbnailGenerator generator,
    IOptions<PhotoLibraryOptions> options,
    ILogger<ThumbnailService> logger)
{
    /// <summary>
    /// Takes up to ThumbnailBatchSize waiting photos, the oldest uploads first, and makes their
    /// thumbnails, ThumbnailWorkers at the same time. Then saves all results in one database write.
    /// </summary>
    /// <remarks>
    /// If the server shuts down during the batch, nothing is saved and the photos stay Pending.
    /// Thumbnails that were already written are simply made again next time.
    /// </remarks>
    public async Task<ThumbnailBatchResult> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;

        // Photos only. Videos also wait as Pending, but they get their picture in Phase 5 ("video
        // posters"). If videos were taken here, the job would find them again and again and never finish.
        // Not the trash: work for nothing, and the purge may delete the file meanwhile. Restore wakes the job.
        var assets = await db.Assets
            .Where(a => a.ThumbStatus == ThumbStatus.Pending && a.Type == AssetType.Photo && a.DeletedAtUtc == null)
            .OrderBy(a => a.UploadedAtUtc)
            .Take(settings.ThumbnailBatchSize)
            .ToListAsync(cancellationToken);

        if (assets.Count == 0)
        {
            return new ThumbnailBatchResult(0, 0, 0);
        }

        // The picture work runs on several threads. Each one writes only its own place in this array;
        // the database is used again only after all are finished (a DbContext is not thread-safe).
        var outcomes = new Outcome[assets.Count];
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = settings.ThumbnailWorkers,
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(Enumerable.Range(0, assets.Count), parallel, (index, token) =>
        {
            outcomes[index] = MakeThumbnails(assets[index], token);
            return ValueTask.CompletedTask;
        });

        for (var i = 0; i < assets.Count; i++)
        {
            assets[i].ThumbStatus = outcomes[i].Status;
            assets[i].ThumbError = ShortReason(outcomes[i].Error);
            if (outcomes[i].Size is { } size)
            {
                assets[i].Width = size.Width;
                assets[i].Height = size.Height;
            }

            if (outcomes[i].Status == ThumbStatus.Ready)
            {
                // New files: a new version, so the thumbnail links change and browsers fetch the new files.
                assets[i].ThumbVersion++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        var result = new ThumbnailBatchResult(
            Ready: outcomes.Count(o => o.Status == ThumbStatus.Ready),
            Failed: outcomes.Count(o => o.Status == ThumbStatus.Failed),
            TryAgainLater: outcomes.Count(o => o.Status == ThumbStatus.Pending));

        logger.LogInformation(
            "Thumbnails: {Ready} ready, {Failed} failed, {TryAgainLater} to try again later",
            result.Ready, result.Failed, result.TryAgainLater);

        return result;
    }

    /// <summary>The new status of one photo, its upright size when it worked, and the reason when it failed.</summary>
    private readonly record struct Outcome(ThumbStatus Status, ThumbnailResult? Size = null, string? Error = null);

    private static Outcome Failed(string reason) => new(ThumbStatus.Failed, Error: reason);

    /// <summary>The reason as the database keeps it: at most MaxThumbErrorLength characters.</summary>
    private static string? ShortReason(string? reason) =>
        reason is { Length: > Asset.MaxThumbErrorLength } ? reason[..(Asset.MaxThumbErrorLength - 3)] + "..." : reason;

    private Outcome MakeThumbnails(Asset asset, CancellationToken cancellationToken)
    {
        string originalPath;
        try
        {
            originalPath = layout.ToFullPath(asset.RelativePath);
        }
        catch (ArgumentException)
        {
            logger.LogError("Asset {AssetId} has a path outside the storage root: '{RelativePath}'", asset.Id, asset.RelativePath);
            return Failed("The saved path is outside the storage root.");
        }

        try
        {
            var size = generator.Create(
                originalPath,
                paths.GetPath(asset.Id, ThumbnailSize.Small),
                paths.GetPath(asset.Id, ThumbnailSize.Preview),
                cancellationToken);

            return new Outcome(ThumbStatus.Ready, size);
        }
        catch (ThumbnailException ex)
        {
            // The photo itself is the problem. Trying again will not help.
            logger.LogWarning("No thumbnails for {RelativePath} (asset {AssetId}): {Reason}", asset.RelativePath, asset.Id, ex.Message);
            return Failed(ex.Message); // saved in the row, so the library report can show it
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Something around the photo is the problem (disk full, folder not writable ...). Keep it
            // Pending, so it is tried again later.
            logger.LogError(ex, "Thumbnails for {RelativePath} (asset {AssetId}) failed. They are tried again later", asset.RelativePath, asset.Id);
            return new Outcome(ThumbStatus.Pending);
        }
    }
}
