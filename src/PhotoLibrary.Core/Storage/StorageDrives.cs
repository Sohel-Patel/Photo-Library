namespace PhotoLibrary.Core.Storage;

/// <summary>One drive the wizard offers, with a suggested folder on it.</summary>
/// <param name="SuggestedFolder">For example "D:\PhotoLibrary".</param>
/// <param name="IsRecommended">The one drive the wizard picks first.</param>
public sealed record StorageDriveOption(
    string RootPath,
    StorageDriveKind Kind,
    long TotalBytes,
    long FreeBytes,
    bool IsSystemDrive,
    string SuggestedFolder,
    bool IsRecommended);

/// <summary>Makes the list of drives for the storage step of the wizard.</summary>
public static class StorageDrives
{
    /// <summary>Smaller drives are left out: on Linux these are mostly system mounts (boot partition, snap packages).</summary>
    public const long MinDriveBytes = 1024L * 1024 * 1024;

    /// <summary>
    /// Ready drives that can hold a library (disks, USB drives, network drives), at least 1 GB, sorted by name.
    /// Recommended: the non-system disk with the most free space; if there is none, the system disk.
    /// USB and network drives are never recommended.
    /// </summary>
    public static IReadOnlyList<StorageDriveOption> List(IEnumerable<DriveFacts> drives, string systemDriveRoot)
    {
        var usable = drives
            .Where(drive => drive.IsReady && drive.Kind != StorageDriveKind.Other && drive.TotalBytes >= MinDriveBytes)
            .Select(drive => (Drive: drive, IsSystem: SameRoot(drive.RootPath, systemDriveRoot)))
            .ToList();

        var recommended = usable
            .Where(item => item.Drive.Kind == StorageDriveKind.Fixed)
            .OrderBy(item => item.IsSystem)                         // other disks first
            .ThenByDescending(item => item.Drive.FreeBytes)         // then the most free space
            .Select(item => item.Drive)
            .FirstOrDefault();

        return usable
            .OrderBy(item => item.Drive.RootPath, StringComparer.OrdinalIgnoreCase)
            .Select(item => new StorageDriveOption(
                item.Drive.RootPath,
                item.Drive.Kind,
                item.Drive.TotalBytes,
                item.Drive.FreeBytes,
                item.IsSystem,
                Path.Combine(item.Drive.RootPath, StorageFolderCheck.SuggestedFolderName),
                IsRecommended: ReferenceEquals(item.Drive, recommended)))
            .ToList();
    }

    private static bool SameRoot(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(a),
            Path.TrimEndingDirectorySeparator(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
