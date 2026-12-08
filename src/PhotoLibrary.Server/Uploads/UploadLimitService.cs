using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Core.Uploads;
using PhotoLibrary.Data;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Uploads;

/// <summary>
/// Collects the numbers for <see cref="UploadLimits"/>: what the user and the server already store,
/// the user's quota, the server's storage limit and the free disk space.
/// The server's storage limit is the one in the config file, or else the one chosen in the setup wizard.
/// </summary>
public sealed class UploadLimitService(
    PhotoLibraryDbContext db,
    IDiskSpace diskSpace,
    StorageLayout layout,
    ServerSettingsService serverSettings,
    IOptions<PhotoLibraryOptions> options)
{
    private const long BytesPerMb = 1024L * 1024;
    private const long BytesPerGb = 1024L * BytesPerMb;

    /// <summary>
    /// Returns true if a new file of <paramref name="fileSizeBytes"/> fits. If not, <c>Reason</c> says why.
    /// Photos in the trash count too: they still use space until they are deleted for good.
    /// </summary>
    public async Task<(bool Allowed, string Reason)> CheckAsync(
        Guid ownerId, long fileSizeBytes, CancellationToken cancellationToken)
    {
        var input = await ReadNumbersAsync(ownerId, fileSizeBytes, cancellationToken);
        var allowed = UploadLimits.IsAllowed(input, out var reason);
        return (allowed, reason);
    }

    /// <summary>
    /// Collects the numbers once, for the upload check AND for <c>GET /server/status</c>, so both always
    /// use the same sums. <paramref name="fileSizeBytes"/> is the size of the new file (the status asks with 1).
    /// </summary>
    public async Task<UploadLimitInput> ReadNumbersAsync(
        Guid ownerId, long fileSizeBytes, CancellationToken cancellationToken)
    {
        var settings = options.Value;

        var quota = await db.Users
            .Where(u => u.Id == ownerId)
            .Select(u => u.QuotaBytes)
            .SingleOrDefaultAsync(cancellationToken);

        var userUsed = await db.Assets
            .Where(a => a.OwnerId == ownerId)
            .SumAsync(a => a.SizeBytes, cancellationToken);

        var serverUsed = await db.Assets.SumAsync(a => a.SizeBytes, cancellationToken);
        var serverMaxGb = await serverSettings.GetEffectiveMaxStorageGbAsync(cancellationToken);

        return new UploadLimitInput(
            FileSizeBytes: fileSizeBytes,
            MaxFileSizeBytes: settings.MaxUploadSizeMb * BytesPerMb,
            UserUsedBytes: userUsed,
            UserQuotaBytes: quota,
            ServerUsedBytes: serverUsed,
            ServerMaxBytes: serverMaxGb * BytesPerGb,
            FreeDiskBytes: diskSpace.GetFreeBytes(layout.Root),
            MinFreeDiskBytes: settings.MinFreeSpaceGb * BytesPerGb);
    }
}
