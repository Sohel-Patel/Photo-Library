using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

public class StorageDrivesTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private static readonly string SystemRoot = OperatingSystem.IsWindows() ? @"C:\" : "/";

    private static string Root(char letter) =>
        OperatingSystem.IsWindows() ? $@"{letter}:\" : $"/mnt/{char.ToLowerInvariant(letter)}";

    private static readonly DriveFacts SystemDisk = new(SystemRoot, StorageDriveKind.Fixed, true, 500 * Gb, 300 * Gb);

    [Fact]
    public void DriveList_SuggestsBiggestNonSystemDrive()
    {
        DriveFacts[] drives =
        [
            SystemDisk,                                                                  // most free, but the system disk
            new(Root('D'), StorageDriveKind.Fixed, true, 300 * Gb, 100 * Gb),
            new(Root('F'), StorageDriveKind.Fixed, true, 1000 * Gb, 200 * Gb),
            new(Root('E'), StorageDriveKind.Removable, true, 2000 * Gb, 1900 * Gb), // USB: never recommended
        ];

        var list = StorageDrives.List(drives, SystemRoot);

        var recommended = Assert.Single(list, drive => drive.IsRecommended);
        Assert.Equal(Root('F'), recommended.RootPath);
        Assert.Equal(Path.Combine(Root('F'), "PhotoLibrary"), recommended.SuggestedFolder);
        Assert.Equal(4, list.Count);
        Assert.Single(list, drive => drive.IsSystemDrive);
    }

    [Fact]
    public void DriveList_WithOnlySystemDrive_RecommendsIt()
    {
        var list = StorageDrives.List([SystemDisk], SystemRoot);

        var only = Assert.Single(list);
        Assert.True(only.IsRecommended);
        Assert.True(only.IsSystemDrive);
    }

    [Fact]
    public void DriveList_NeverRecommendsUsbOrNetwork()
    {
        DriveFacts[] drives =
        [
            new(Root('E'), StorageDriveKind.Removable, true, 64 * Gb, 60 * Gb),
            new(Root('N'), StorageDriveKind.Network, true, 2000 * Gb, 1000 * Gb),
        ];

        var list = StorageDrives.List(drives, SystemRoot);

        Assert.Equal(2, list.Count);
        Assert.DoesNotContain(list, drive => drive.IsRecommended);
    }

    [Fact]
    public void DriveList_SkipsNotReadyAndTinyDrives()
    {
        DriveFacts[] drives =
        [
            SystemDisk,
            new(Root('X'), StorageDriveKind.Removable, false, 0, 0),                 // empty card reader
            new(Root('B'), StorageDriveKind.Fixed, true, 512L * 1024 * 1024, 100),   // 0.5 GB boot partition
            new(Root('R'), StorageDriveKind.Other, true, 4 * Gb, 0),                 // DVD
        ];

        var list = StorageDrives.List(drives, SystemRoot);

        Assert.Equal(SystemRoot, Assert.Single(list).RootPath);
    }

    [Fact]
    public void RealDrives_CanBeRead()
    {
        // This computer has at least one ready drive (the one the tests run from).
        var drives = DriveReader.ReadAll();

        Assert.Contains(drives, drive => drive.IsReady && drive.TotalBytes > 0);
        Assert.NotEmpty(DriveReader.SystemDriveRoot());
    }
}
