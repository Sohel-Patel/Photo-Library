using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;
using PhotoLibrary.Server.Uploads;

namespace PhotoLibrary.Server.Admin;

/// <summary>
/// Task 4.6d (plan answer Q1). Since version 0.2.0 the admin account has no library. A database from 0.1.0 can still hold
/// photos that belong to the admin. The rules simply apply: the admin cannot reach them. At start this only COUNTS what the
/// admin owns and, if there is anything, writes ONE warning line to the log. It changes nothing: no row, no file.
/// </summary>
internal sealed class AdminLibraryWarning(
    IServiceScopeFactory scopes,
    StorageLayout layout,
    ILogger<AdminLibraryWarning> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();

        var adminIds = await (from ur in db.UserRoles
                              join r in db.Roles on ur.RoleId equals r.Id
                              where r.Name == Roles.Admin
                              select ur.UserId).ToListAsync(cancellationToken);
        if (adminIds.Count == 0)
        {
            return; // setup is not done yet
        }

        var assets = await db.Assets.CountAsync(a => adminIds.Contains(a.OwnerId), cancellationToken);
        var fingerprints = await db.DeletedFingerprints.CountAsync(f => adminIds.Contains(f.OwnerId), cancellationToken);
        var unfinished = CountUnfinishedUploads(adminIds);
        if (assets + fingerprints + unfinished == 0)
        {
            return;
        }

        logger.LogWarning(
            "The admin account owns {Assets} items ({Fingerprints} remembered deleted-forever fingerprints, {Unfinished} unfinished uploads). "
            + "Admin accounts have no library since 0.2.0: nobody can see them. Nothing was changed.",
            assets, fingerprints, unfinished);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Upload ids start with the owner's id (<see cref="UploadFileId"/>); each upload has a few files with the same id in their names.</summary>
    private int CountUnfinishedUploads(IReadOnlyCollection<Guid> adminIds)
    {
        if (!Directory.Exists(layout.UploadsTmp))
        {
            return 0;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(layout.UploadsTmp))
        {
            var id = Path.GetFileName(file).Split('.')[0];
            if (UploadFileId.TryGetOwner(id, out var owner) && adminIds.Contains(owner))
            {
                ids.Add(id);
            }
        }

        return ids.Count;
    }
}
