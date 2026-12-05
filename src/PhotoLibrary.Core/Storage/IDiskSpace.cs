namespace PhotoLibrary.Core.Storage;

/// <summary>
/// Tells how much free space a disk has. It is an interface so tests can pretend the disk is
/// almost full without really filling a disk.
/// </summary>
public interface IDiskSpace
{
    /// <summary>Free bytes that this program may use on the disk that holds <paramref name="path"/>.</summary>
    long GetFreeBytes(string path);
}
