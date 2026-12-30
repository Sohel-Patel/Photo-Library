using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Configuration;

/// <summary>
/// Checks the settings when the server starts. If a value is wrong, the server stops
/// at once with a clear message instead of failing later in a confusing way.
/// </summary>
public sealed class PhotoLibraryOptionsValidator : IValidateOptions<PhotoLibraryOptions>
{
    public ValidateOptionsResult Validate(string? name, PhotoLibraryOptions options)
    {
        var errors = new List<string>();

        // An empty StorageRoot is allowed: the server then starts in setup mode and the wizard chooses the folder.
        if (!string.IsNullOrWhiteSpace(options.StorageRoot) && !Path.IsPathFullyQualified(options.StorageRoot))
        {
            errors.Add($"StorageRoot must be an absolute path, but it is '{options.StorageRoot}'.");
        }

        // Empty = not known yet. Anything else must be a real library id, or it could never match a marker.
        if (!string.IsNullOrEmpty(options.LibraryId) && !LibraryMarker.IsValidId(options.LibraryId))
        {
            errors.Add($"LibraryId must be empty or 32 hex characters (0-9, a-f), but it is '{options.LibraryId}'.");
        }

        if (options.Port is < 1 or > 65535)
        {
            errors.Add($"Port must be between 1 and 65535, but it is {options.Port}.");
        }

        if (options.HttpsPort is < 0 or > 65535)
        {
            errors.Add($"HttpsPort must be between 1 and 65535, or 0 to turn encrypted connections off, but it is {options.HttpsPort}.");
        }
        else if (options.HttpsPort != 0 && options.HttpsPort == options.Port)
        {
            errors.Add($"HttpsPort and Port must not be the same (both are {options.Port}). Choose another HttpsPort, or 0 to turn encrypted connections off.");
        }

        if (options.ShutdownTimeoutSeconds is < 1 or > 120)
        {
            errors.Add($"ShutdownTimeoutSeconds must be between 1 and 120, but it is {options.ShutdownTimeoutSeconds}.");
        }

        if (options.LibraryRecheckSeconds is < 1 or > 3600)
        {
            errors.Add($"LibraryRecheckSeconds must be between 1 and 3600, but it is {options.LibraryRecheckSeconds}.");
        }

        if (options.MaxStorageGb is <= 0)
        {
            errors.Add($"MaxStorageGb must be greater than 0 (or left empty for no limit), but it is {options.MaxStorageGb}.");
        }

        if (options.MinFreeSpaceGb < 0)
        {
            errors.Add($"MinFreeSpaceGb must be 0 or more, but it is {options.MinFreeSpaceGb}.");
        }

        if (options.MaxHashesPerCheck < 1)
        {
            errors.Add($"MaxHashesPerCheck must be 1 or more, but it is {options.MaxHashesPerCheck}.");
        }

        if (options.AssetPageSize < 1)
        {
            errors.Add($"AssetPageSize must be 1 or more, but it is {options.AssetPageSize}.");
        }

        // The upper end: every id is one value in a database command, and SQLite allows about 32,000 values in one command.
        if (options.MaxAssetsPerChange is < 1 or > 10_000)
        {
            errors.Add($"MaxAssetsPerChange must be between 1 and 10000, but it is {options.MaxAssetsPerChange}.");
        }

        if (options.MaxUploadSizeMb < 1)
        {
            errors.Add($"MaxUploadSizeMb must be 1 or more, but it is {options.MaxUploadSizeMb}.");
        }

        if (options.UploadExpirationHours < 1)
        {
            errors.Add($"UploadExpirationHours must be 1 or more, but it is {options.UploadExpirationHours}.");
        }

        if (options.UploadCleanupIntervalMinutes < 1)
        {
            errors.Add($"UploadCleanupIntervalMinutes must be 1 or more, but it is {options.UploadCleanupIntervalMinutes}.");
        }

        if (options.ThumbnailSmallPx < 1)
        {
            errors.Add($"ThumbnailSmallPx must be 1 or more, but it is {options.ThumbnailSmallPx}.");
        }

        if (options.ThumbnailPreviewPx < options.ThumbnailSmallPx)
        {
            errors.Add($"ThumbnailPreviewPx ({options.ThumbnailPreviewPx}) must not be smaller than ThumbnailSmallPx ({options.ThumbnailSmallPx}).");
        }

        if (options.ThumbnailQuality is < 1 or > 100)
        {
            errors.Add($"ThumbnailQuality must be between 1 and 100, but it is {options.ThumbnailQuality}.");
        }

        if (options.ThumbnailMemoryLimitMb < 1)
        {
            errors.Add($"ThumbnailMemoryLimitMb must be 1 or more, but it is {options.ThumbnailMemoryLimitMb}.");
        }

        if (options.ThumbnailWorkers < 1)
        {
            errors.Add($"ThumbnailWorkers must be 1 or more, but it is {options.ThumbnailWorkers}.");
        }

        if (options.ThumbnailBatchSize < 1)
        {
            errors.Add($"ThumbnailBatchSize must be 1 or more, but it is {options.ThumbnailBatchSize}.");
        }

        if (options.ThumbnailCheckIntervalMinutes < 1)
        {
            errors.Add($"ThumbnailCheckIntervalMinutes must be 1 or more, but it is {options.ThumbnailCheckIntervalMinutes}.");
        }

        if (options.TrashDays < 1)
        {
            errors.Add($"TrashDays must be 1 or more, but it is {options.TrashDays}.");
        }

        if (options.TrashPurgeIntervalMinutes < 1)
        {
            errors.Add($"TrashPurgeIntervalMinutes must be 1 or more, but it is {options.TrashPurgeIntervalMinutes}.");
        }

        if (options.DatabaseCopyIntervalHours < 1)
        {
            errors.Add($"DatabaseCopyIntervalHours must be 1 or more, but it is {options.DatabaseCopyIntervalHours}.");
        }

        if (options.DatabaseDailyCopiesToKeep < 1)
        {
            errors.Add($"DatabaseDailyCopiesToKeep must be 1 or more, but it is {options.DatabaseDailyCopiesToKeep}.");
        }

        if (options.VideoFrameTimeoutSeconds < 1)
        {
            errors.Add($"VideoFrameTimeoutSeconds must be 1 or more, but it is {options.VideoFrameTimeoutSeconds}.");
        }

        foreach (var address in options.PairingAddresses ?? [])
        {
            if (!PairingAddress.TryNormalize(address, out _))
            {
                errors.Add($"PairingAddresses must hold plain server addresses like 'http://192.168.1.20:5080' or 'https://photos.example.com', but one is '{address}'.");
            }
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
