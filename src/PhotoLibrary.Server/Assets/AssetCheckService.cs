using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Assets;

/// <summary>What the duplicate check found for a batch of hashes (both lists keep the order they were sent in).</summary>
/// <param name="Missing">Neither a photo nor a remembered fingerprint: upload these.</param>
/// <param name="DeletedOnServer">The user deleted these forever: a fingerprint and no photo. Do not upload.</param>
public sealed record AssetCheckResult(IReadOnlyList<string> Missing, IReadOnlyList<string> DeletedOnServer);

/// <summary>
/// The duplicate check before an upload: which of these hashes does this user not have yet,
/// and which ones did this user delete forever?
/// </summary>
public sealed class AssetCheckService(PhotoLibraryDbContext db)
{
    /// <param name="ownerId">Only this user's photos count. Another user's copy of the same photo does not.</param>
    /// <param name="hashes">Already checked, lower case and without repeats.</param>
    public async Task<AssetCheckResult> CheckAsync(
        Guid ownerId, IReadOnlyList<string> hashes, CancellationToken cancellationToken)
    {
        // One query over the photos for the whole batch. Photos in the trash count as "already have it":
        // the unique (OwnerId, Sha256) index would refuse a second copy anyway.
        var found = await db.Assets
            .AsNoTracking()
            .Where(a => a.OwnerId == ownerId && hashes.Contains(a.Sha256))
            .Select(a => a.Sha256)
            .ToListAsync(cancellationToken);
        var foundSet = found.ToHashSet();

        // One query over the fingerprints of items deleted forever (task 3.6).
        var remembered = await db.DeletedFingerprints
            .AsNoTracking()
            .Where(f => f.OwnerId == ownerId && hashes.Contains(f.Sha256))
            .Select(f => f.Sha256)
            .ToListAsync(cancellationToken);
        var rememberedSet = remembered.ToHashSet();

        // A photo that is there wins over a fingerprint (it came back, for example by hand into library/).
        var missing = hashes.Where(h => !foundSet.Contains(h) && !rememberedSet.Contains(h)).ToList();
        var deleted = hashes.Where(h => !foundSet.Contains(h) && rememberedSet.Contains(h)).ToList();
        return new AssetCheckResult(missing, deleted);
    }

    /// <summary>
    /// "Forget" (task 3.6b): removes this user's remembered fingerprints for these hashes, so the next backup uploads
    /// the photos again. Only this user's own are touched. A hash that is not remembered is not an error.
    /// </summary>
    /// <param name="hashes">Already checked, lower case and without repeats.</param>
    /// <returns>How many fingerprints were really removed.</returns>
    public async Task<int> ForgetAsync(Guid ownerId, IReadOnlyList<string> hashes, CancellationToken cancellationToken) =>
        await db.DeletedFingerprints
            .Where(f => f.OwnerId == ownerId && hashes.Contains(f.Sha256))
            .ExecuteDeleteAsync(cancellationToken);
}
