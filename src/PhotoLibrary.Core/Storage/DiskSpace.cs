namespace PhotoLibrary.Core.Storage;

/// <summary>The real disk, read with <see cref="DriveInfo"/>.</summary>
/// <remarks>
/// On Windows, DriveInfo looks at the drive letter of the path (D:\ for D:\PhotoLibrary).
/// On Linux, it asks the system about the disk that holds the path.
/// </remarks>
public sealed class DiskSpace : IDiskSpace
{
    public long GetFreeBytes(string path) => new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace;
}
