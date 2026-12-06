using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

public class StorageFolderCheckTests
{
    private const long Gb = 1024L * 1024 * 1024;
    private const long MinFree = 5 * Gb;

    // Fake drives. On Windows they are drive letters (C:\, D:\), on Linux mount folders (/, /mnt/d).
    private static readonly string SystemRoot = OperatingSystem.IsWindows() ? @"C:\" : "/";

    private static string Root(char letter) =>
        OperatingSystem.IsWindows() ? $@"{letter}:\" : $"/mnt/{char.ToLowerInvariant(letter)}";

    private static readonly DriveFacts SystemDisk = new(SystemRoot, StorageDriveKind.Fixed, true, 500 * Gb, 100 * Gb);
    private static readonly DriveFacts DataDisk = new(Root('D'), StorageDriveKind.Fixed, true, 1000 * Gb, 800 * Gb);
    private static readonly DriveFacts UsbDisk = new(Root('E'), StorageDriveKind.Removable, true, 64 * Gb, 60 * Gb);
    private static readonly DriveFacts NetworkDisk = new(Root('N'), StorageDriveKind.Network, true, 2000 * Gb, 1000 * Gb);
    private static readonly DriveFacts DvdDrive = new(Root('R'), StorageDriveKind.Other, true, 4 * Gb, 0);
    private static readonly DriveFacts EmptyCardReader = new(Root('X'), StorageDriveKind.Removable, false, 0, 0);

    private static readonly DriveFacts[] Drives = [SystemDisk, DataDisk, UsbDisk, NetworkDisk, DvdDrive, EmptyCardReader];

    /// <summary>Checks a path on the fake drives; the folder does not exist yet unless a test says otherwise.</summary>
    private static StorageFolderReport Check(string path, FolderFacts? folder = null, IReadOnlyList<DriveFacts>? drives = null) =>
        StorageFolderCheck.Check(path, drives ?? Drives, SystemRoot, MinFree, _ => folder ?? FolderFacts.Missing);

    [Fact]
    public void FolderOnOtherFixedDrive_HasNoWarnings()
    {
        var report = Check(Path.Combine(Root('D'), "Photos"));

        Assert.True(report.CanUse);
        Assert.False(report.NeedsConfirmation);
        Assert.Empty(report.Issues);
        Assert.Equal(800 * Gb, report.FreeBytes);
        Assert.Equal(1000 * Gb, report.TotalBytes);
        Assert.False(report.IsSystemDrive);
    }

    [Fact]
    public void RelativePath_IsRefused()
    {
        var report = Check("Photos");

        Assert.False(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.NotFullPath));
    }

    [Fact]
    public void EmptyPath_IsRefused()
    {
        Assert.True(Check("   ").Has(StorageFolderIssueCode.NotFullPath));
    }

    [Fact]
    public void UncPath_IsRefused()
    {
        // Free space cannot be read on \\computer\share, so uploads would fail later.
        var report = Check(@"\\nas\photos");

        Assert.False(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.NetworkPath));
    }

    [Fact]
    public void QuotesAndSpaces_AreRemoved()
    {
        // Windows Explorer's "Copy as path" puts quotes around the path.
        var folder = Path.Combine(Root('D'), "Photos");

        var report = Check($"  \"{folder}\"  ");

        Assert.True(report.CanUse);
        Assert.Equal(folder, report.Path);
    }

    [Fact]
    public void DotDotInPath_IsResolved()
    {
        var report = Check(Path.Combine(Root('D'), "Photos", "..", "Library"));

        Assert.Equal(Path.Combine(Root('D'), "Library"), report.Path);
    }

    [Fact]
    public void MissingDrive_IsRefused()
    {
        var report = Check(Path.Combine(Root('Q'), "Photos"), drives: [DataDisk]);

        Assert.False(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.DriveMissing));
    }

    [Fact]
    public void DriveThatIsNotReady_IsRefused()
    {
        var report = Check(Path.Combine(Root('X'), "Photos"));

        Assert.False(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.DriveNotReady));
    }

    [Fact]
    public void DvdOrMemoryDrive_IsRefused()
    {
        var report = Check(Path.Combine(Root('R'), "Photos"));

        Assert.False(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.UnsupportedDrive));
    }

    [Fact]
    public void FreeSpaceBelowMinimum_IsRefused()
    {
        var fullDisk = DataDisk with { FreeBytes = 4 * Gb };

        var report = Check(Path.Combine(Root('D'), "Photos"), drives: [SystemDisk, fullDisk]);

        Assert.False(report.CanUse);
        var issue = Assert.Single(report.Issues);
        Assert.Equal(StorageFolderIssueCode.NotEnoughSpace, issue.Code);
        Assert.Contains("4.0 GB", issue.Message);
        Assert.Contains("5.0 GB", issue.Message);
    }

    [Fact]
    public void FolderOnSystemDrive_GivesSystemDriveWarning()
    {
        var report = Check(Path.Combine(SystemRoot, "PhotoLibrary"));

        Assert.True(report.CanUse);
        Assert.True(report.NeedsConfirmation);
        Assert.True(report.IsSystemDrive);
        Assert.True(report.Has(StorageFolderIssueCode.SystemDrive));
    }

    [Fact]
    public void FolderOnNetworkDrive_GivesNetworkWarning()
    {
        var report = Check(Path.Combine(Root('N'), "Photos"));

        Assert.True(report.CanUse);
        Assert.True(report.NeedsConfirmation);
        Assert.True(report.Has(StorageFolderIssueCode.NetworkDrive));
    }

    [Fact]
    public void FolderOnUsbDrive_GivesRemovableWarning()
    {
        var report = Check(Path.Combine(Root('E'), "Photos"));

        Assert.True(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.RemovableDrive));
    }

    [Fact]
    public void FolderOnMountedDrive_UsesThatDrive()
    {
        // A disk mounted inside a folder of the system disk (normal on Linux, possible on Windows):
        // the folder is on the mounted disk, so there is no system drive warning.
        var mountPoint = Path.Combine(SystemRoot, "mnt", "big");
        var mounted = new DriveFacts(mountPoint, StorageDriveKind.Fixed, true, 4000 * Gb, 3000 * Gb);

        var report = Check(Path.Combine(mountPoint, "Photos"), drives: [SystemDisk, mounted]);

        Assert.Empty(report.Issues);
        Assert.Equal(3000 * Gb, report.FreeBytes);
    }

    [Fact]
    public void DriveRoot_SuggestsASubfolder()
    {
        var report = Check(Root('D'), new FolderFacts(IsFile: false, Exists: true, IsEmpty: false, HasLibrary: false));

        Assert.True(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.DriveRoot));
        Assert.False(report.Has(StorageFolderIssueCode.NotEmpty)); // one warning is enough for a drive root
        Assert.Equal(Path.Combine(Root('D'), "PhotoLibrary"), report.SuggestedPath);
    }

    [Fact]
    public void FolderWithoutPermission_IsRefused()
    {
        var report = Check(Path.Combine(Root('D'), "Secret"),
            new FolderFacts(IsFile: false, Exists: true, IsEmpty: false, HasLibrary: false, CanRead: false));

        Assert.False(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.NoAccess));
    }

    // The next tests read a real temp folder (FolderFacts.Read); only the drive list is fake.

    [Fact]
    public void PathThatIsAFile_IsRefused()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(Path.GetDirectoryName(temp.Path)!);
        File.WriteAllText(temp.Path, "not a folder");

        var report = CheckReal(temp.Path);

        Assert.False(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.IsAFile));
    }

    [Fact]
    public void NonEmptyFolder_GivesNotEmptyWarning()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);
        File.WriteAllText(Path.Combine(temp.Path, "holiday.jpg"), "x");

        var report = CheckReal(temp.Path);

        Assert.True(report.CanUse);
        Assert.True(report.Has(StorageFolderIssueCode.NotEmpty));
    }

    [Fact]
    public void EmptyFolder_HasNoWarnings()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(temp.Path);

        Assert.Empty(CheckReal(temp.Path).Issues);
    }

    [Fact]
    public void FolderWithLibrary_IsAnExistingLibrary()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(Path.Combine(temp.Path, "data"));
        File.WriteAllText(Path.Combine(temp.Path, "data", "library.db"), "x");

        var report = CheckReal(temp.Path);

        Assert.True(report.CanUse);
        Assert.True(report.IsExistingLibrary);
        Assert.False(report.Has(StorageFolderIssueCode.NotEmpty)); // a library is not "some other files"
        Assert.False(report.NeedsConfirmation);
    }

    [Fact]
    public void CheckingAFolder_WritesNothing()
    {
        using var temp = new TempFolder();

        CheckReal(temp.Path);

        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public void Gigabytes_AreShownWithOneDecimal()
    {
        Assert.Equal("1.5 GB", StorageFolderCheck.Gigabytes(1536L * 1024 * 1024));
        Assert.Equal("0.0 GB", StorageFolderCheck.Gigabytes(0));
    }

    /// <summary>A real path on a fake big disk that holds the temp folder (not the system drive, so no warning).</summary>
    private static StorageFolderReport CheckReal(string path)
    {
        var tempDrive = new DriveFacts(Path.GetPathRoot(path)!, StorageDriveKind.Fixed, true, 1000 * Gb, 800 * Gb);
        return StorageFolderCheck.Check(path, [tempDrive], systemDriveRoot: Root('Z'), MinFree);
    }
}
