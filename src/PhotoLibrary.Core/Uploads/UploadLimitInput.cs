namespace PhotoLibrary.Core.Uploads;

/// <summary>Everything <see cref="UploadLimits"/> needs to decide if one upload is allowed. All sizes are in bytes.</summary>
/// <param name="FileSizeBytes">Size of the new file.</param>
/// <param name="MaxFileSizeBytes">The largest file the server accepts.</param>
/// <param name="UserUsedBytes">What this user already stores.</param>
/// <param name="UserQuotaBytes">The user's limit. Null means no per-user limit.</param>
/// <param name="ServerUsedBytes">What all users together already store.</param>
/// <param name="ServerMaxBytes">The server's limit (MaxStorageGb). Null means no server limit.</param>
/// <param name="FreeDiskBytes">Free space on the disk right now.</param>
/// <param name="MinFreeDiskBytes">Free space that must stay free after the upload (MinFreeSpaceGb).</param>
public sealed record UploadLimitInput(
    long FileSizeBytes,
    long MaxFileSizeBytes,
    long UserUsedBytes,
    long? UserQuotaBytes,
    long ServerUsedBytes,
    long? ServerMaxBytes,
    long FreeDiskBytes,
    long MinFreeDiskBytes);
