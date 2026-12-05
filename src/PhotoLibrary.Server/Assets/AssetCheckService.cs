using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Assets;

/// <summary>
/// The duplicate check before an upload: which of these hashes does this user not have yet?
/// </summary>
public sealed class AssetCheckService(PhotoLibraryDbContext db)
{
    /// <param name="ownerId">Only this user's photos count. Another user's copy of the same photo does not.</param>
    /// <param name="hashes">Already checked, lower case and without repeats.</param>
    /// <returns>The hashes the user does not have, in the same order.</returns>
    public async Task<IReadOnlyList<string>> FindMissingAsync(
        Guid ownerId, IReadOnlyList<string> hashes, CancellationToken cancellationToken)
    {
        // One database query for the whole batch. Photos in the trash count as "already have it":
        // the unique (OwnerId, Sha256) index would refuse a second copy anyway.
        var found = await db.Assets
            .AsNoTracking()
            .Where(a => a.OwnerId == ownerId && hashes.Contains(a.Sha256))
            .Select(a => a.Sha256)
            .ToListAsync(cancellationToken);

        var foundSet = found.ToHashSet();
        return hashes.Where(hash => !foundSet.Contains(hash)).ToList();
    }
}
