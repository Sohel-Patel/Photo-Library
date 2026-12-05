using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Thumbnails;

namespace PhotoLibrary.Server.Assets;

/// <summary>An original file that may be sent to the user.</summary>
/// <param name="FullPath">Where the file is on disk (built by the server, inside the storage root).</param>
/// <param name="MimeType">For the Content-Type header, for example "image/jpeg".</param>
/// <param name="FileName">The name the file had on the phone, for the "Save as" dialog.</param>
public sealed record OriginalFile(string FullPath, string MimeType, string FileName);

/// <summary>
/// Finds the files (thumbnails and originals) of one asset, but only for its owner.
/// Every file endpoint goes through here, so the owner check is in one place.
/// </summary>
/// <remarks>
/// A photo in the trash still belongs to its owner, so its files can still be read (the trash page needs them).
/// </remarks>
public sealed class AssetFileService(
    PhotoLibraryDbContext db,
    StorageLayout layout,
    ThumbnailPaths thumbnailPaths,
    ThumbnailSignal thumbnailSignal,
    ILogger<AssetFileService> logger)
{
    /// <summary>
    /// The full path of a thumbnail, or null when there is none to send: the asset does not exist, belongs to
    /// someone else, or has no thumbnails yet (Pending or Failed).
    /// </summary>
    /// <remarks>
    /// The thumbs folder is "safe to delete". If the database says Ready but the file is gone, the photo is put
    /// back in the queue (Pending) and the thumbnail job is woken, so the thumbnail is made again.
    /// </remarks>
    public async Task<string?> FindThumbnailAsync(
        Guid ownerId, Guid assetId, ThumbnailSize size, CancellationToken cancellationToken)
    {
        var asset = await FindOwnedAsync(ownerId, assetId, cancellationToken);
        if (asset is not { ThumbStatus: ThumbStatus.Ready })
        {
            return null;
        }

        // Built from the asset id only, never from a name the client sent.
        var path = thumbnailPaths.GetPath(asset.Id, size);
        if (File.Exists(path))
        {
            return path;
        }

        logger.LogWarning("Thumbnail of asset {AssetId} is missing ({Path}). It is made again", asset.Id, path);

        // One UPDATE in the database. "AND ThumbStatus = Ready": if the job already changed it, leave it alone.
        await db.Assets
            .Where(a => a.Id == asset.Id && a.ThumbStatus == ThumbStatus.Ready)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ThumbStatus, ThumbStatus.Pending), cancellationToken);
        thumbnailSignal.Notify();

        return null;
    }

    /// <summary>
    /// The original file, or null when there is none to send: the asset does not exist, belongs to someone
    /// else, or its file is missing on disk.
    /// </summary>
    public async Task<OriginalFile?> FindOriginalAsync(Guid ownerId, Guid assetId, CancellationToken cancellationToken)
    {
        var asset = await FindOwnedAsync(ownerId, assetId, cancellationToken);
        if (asset is null)
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = layout.ToFullPath(asset.RelativePath);
        }
        catch (ArgumentException)
        {
            logger.LogError("Asset {AssetId} has a path outside the storage root: '{RelativePath}'", asset.Id, asset.RelativePath);
            return null;
        }

        if (!File.Exists(fullPath))
        {
            logger.LogWarning("Original of asset {AssetId} is missing: {RelativePath}", asset.Id, asset.RelativePath);
            return null;
        }

        return new OriginalFile(fullPath, asset.MimeType, asset.OriginalFileName);
    }

    /// <summary>The asset, only if it belongs to <paramref name="ownerId"/>. Someone else's asset looks like "not found".</summary>
    private Task<Asset?> FindOwnedAsync(Guid ownerId, Guid assetId, CancellationToken cancellationToken) =>
        db.Assets
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == assetId && a.OwnerId == ownerId, cancellationToken);
}
