namespace PhotoLibrary.Core.Storage;

/// <summary>What kind of disk a drive is, as far as the storage folder choice cares.</summary>
public enum StorageDriveKind
{
    /// <summary>A disk inside the computer (or always connected).</summary>
    Fixed,

    /// <summary>A USB stick, USB disk or memory card.</summary>
    Removable,

    /// <summary>A folder on another computer (mapped network drive, NFS, SMB).</summary>
    Network,

    /// <summary>CD/DVD, a memory disk (emptied at restart) or an unknown type: cannot hold the library.</summary>
    Other,
}

/// <summary>
/// One drive of this computer, as far as we need to know it. Passed in as a plain record,
/// so tests can describe any disk without having it.
/// </summary>
/// <param name="RootPath">For example "D:\" on Windows, or "/" and "/mnt/usb" on Linux.</param>
/// <param name="IsReady">False for an empty card reader or a network drive that is offline: size and free space are then 0.</param>
public sealed record DriveFacts(string RootPath, StorageDriveKind Kind, bool IsReady, long TotalBytes, long FreeBytes);

/// <summary>Reads the real drives of this computer.</summary>
public static class DriveReader
{
    /// <summary>
    /// The root of the disk the operating system runs from: "C:\" on Windows (from the Windows folder), "/" on Linux.
    /// </summary>
    public static string SystemDriveRoot() =>
        OperatingSystem.IsWindows()
            ? Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\"
            : "/";

    /// <summary>All drives. A drive that cannot be read is listed as "not ready".</summary>
    public static IReadOnlyList<DriveFacts> ReadAll()
    {
        var result = new List<DriveFacts>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var kind = ToKind(drive.DriveType);
            try
            {
                result.Add(drive.IsReady
                    ? new DriveFacts(drive.RootDirectory.FullName, kind, IsReady: true, drive.TotalSize, drive.AvailableFreeSpace)
                    : new DriveFacts(drive.RootDirectory.FullName, kind, IsReady: false, 0, 0));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The drive went away or we may not read it: list it, but not as usable.
                result.Add(new DriveFacts(drive.RootDirectory.FullName, kind, IsReady: false, 0, 0));
            }
        }

        return result;
    }

    private static StorageDriveKind ToKind(DriveType type) => type switch
    {
        DriveType.Fixed => StorageDriveKind.Fixed,
        DriveType.Removable => StorageDriveKind.Removable,
        DriveType.Network => StorageDriveKind.Network,
        _ => StorageDriveKind.Other, // CDRom, Ram (tmpfs), NoRootDirectory, Unknown (Linux /proc, /sys ...)
    };
}
