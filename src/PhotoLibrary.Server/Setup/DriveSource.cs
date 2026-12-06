using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Server.Setup;

/// <summary>
/// Where the setup wizard gets the drives of this computer. Tests register their own (fake disks),
/// so results are the same on every computer.
/// </summary>
public sealed record DriveSource(Func<IReadOnlyList<DriveFacts>> ReadDrives, string SystemDriveRoot)
{
    /// <summary>The real drives of this computer.</summary>
    public static DriveSource Real { get; } = new(DriveReader.ReadAll, DriveReader.SystemDriveRoot());
}
