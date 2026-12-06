namespace PhotoLibrary.Core.Storage;

/// <summary>How serious a message about a storage folder is.</summary>
public enum IssueSeverity
{
    /// <summary>Good to know, nothing to decide (for example: a library is already there).</summary>
    Info,

    /// <summary>The folder can be used, but the person must confirm it ("Use this folder anyway").</summary>
    Warning,

    /// <summary>The folder cannot be used.</summary>
    Error,
}

/// <summary>Every message the folder check can give. The web app may use the code to choose an icon or a step.</summary>
public enum StorageFolderIssueCode
{
    NotFullPath,
    NetworkPath,
    DriveMissing,
    DriveNotReady,
    UnsupportedDrive,
    IsAFile,
    NoAccess,
    NotEnoughSpace,
    SystemDrive,
    NetworkDrive,
    RemovableDrive,
    DriveRoot,
    NotEmpty,
    ExistingLibrary,
}

/// <summary>One message about the chosen folder, in plain English for the wizard.</summary>
public sealed record StorageFolderIssue(StorageFolderIssueCode Code, IssueSeverity Severity, string Message);

/// <summary>The result of <see cref="StorageFolderCheck.Check"/>.</summary>
/// <param name="Path">The folder as the server will use it (full path, no quotes, no "..").</param>
/// <param name="FreeBytes">Free space on the folder's drive, or null when the drive is unknown.</param>
/// <param name="TotalBytes">Size of the folder's drive, or null when the drive is unknown.</param>
/// <param name="SuggestedPath">A better folder to use, for example "D:\PhotoLibrary" when the drive root was chosen.</param>
public sealed record StorageFolderReport(
    string Path,
    IReadOnlyList<StorageFolderIssue> Issues,
    long? FreeBytes,
    long? TotalBytes,
    StorageDriveKind? DriveKind,
    bool IsSystemDrive,
    string? SuggestedPath)
{
    /// <summary>No errors: the folder can be used (warnings must be confirmed first).</summary>
    public bool CanUse => Issues.All(issue => issue.Severity != IssueSeverity.Error);

    /// <summary>The person must tick "Use this folder anyway" first.</summary>
    public bool NeedsConfirmation => Issues.Any(issue => issue.Severity == IssueSeverity.Warning);

    /// <summary>The folder already holds a library: its accounts and photos are used.</summary>
    public bool IsExistingLibrary => Issues.Any(issue => issue.Code == StorageFolderIssueCode.ExistingLibrary);

    public bool Has(StorageFolderIssueCode code) => Issues.Any(issue => issue.Code == code);
}

/// <summary>
/// Checks a folder the person wants to use as the storage root: is it possible, and is it a good idea?
/// Only reads; it never makes or changes anything. Drives are passed in, so tests need no real disks.
/// </summary>
public static class StorageFolderCheck
{
    /// <summary>The folder name suggested inside a drive, for example "D:\PhotoLibrary".</summary>
    public const string SuggestedFolderName = "PhotoLibrary";

    /// <param name="input">What the person typed. Spaces and quotes around it are removed ("Copy as path" in Windows adds quotes).</param>
    /// <param name="drives">The drives of this computer (<see cref="DriveReader.ReadAll"/>).</param>
    /// <param name="systemDriveRoot">The drive the operating system runs from (<see cref="DriveReader.SystemDriveRoot"/>).</param>
    /// <param name="minFreeBytes">MinFreeSpaceGb in bytes: uploads stop below this, so a drive with less is refused.</param>
    /// <param name="readFolder">Reads what is at the path now; <see cref="FolderFacts.Read"/> unless a test gives its own.</param>
    public static StorageFolderReport Check(
        string input,
        IReadOnlyList<DriveFacts> drives,
        string systemDriveRoot,
        long minFreeBytes,
        Func<string, FolderFacts>? readFolder = null)
    {
        var typed = (input ?? "").Trim().Trim('"').Trim();
        var issues = new List<StorageFolderIssue>();

        // 1. The path itself. "\\server\share" paths are refused: free space cannot be read there, so uploads would fail.
        if (typed.StartsWith(@"\\", StringComparison.Ordinal) || typed.StartsWith("//", StringComparison.Ordinal))
        {
            return Refused(typed, StorageFolderIssueCode.NetworkPath,
                @"Network paths (\\computer\folder) are not supported. Use a disk of this computer.");
        }

        if (typed.Length == 0 || !Path.IsPathFullyQualified(typed))
        {
            return Refused(typed, StorageFolderIssueCode.NotFullPath,
                OperatingSystem.IsWindows()
                    ? @"Type a full folder path, for example D:\PhotoLibrary."
                    : "Type a full folder path, for example /srv/photolibrary.");
        }

        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(typed));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Refused(typed, StorageFolderIssueCode.NotFullPath, "This is not a valid folder path.");
        }

        // 2. The drive that holds the folder.
        var drive = FindDrive(fullPath, drives);
        if (drive is null)
        {
            return Refused(fullPath, StorageFolderIssueCode.DriveMissing, "This drive does not exist on this computer.");
        }

        var isSystemDrive = SamePath(drive.RootPath, systemDriveRoot);
        if (!drive.IsReady)
        {
            return Refused(fullPath, StorageFolderIssueCode.DriveNotReady,
                "This drive is not ready (no disk inside, or not connected).", drive, isSystemDrive);
        }

        if (drive.Kind == StorageDriveKind.Other)
        {
            return Refused(fullPath, StorageFolderIssueCode.UnsupportedDrive,
                "This drive cannot hold the library (CD/DVD, a memory disk that is emptied at restart, or an unknown type).",
                drive, isSystemDrive);
        }

        // 3. What is at the path now.
        var folder = (readFolder ?? FolderFacts.Read)(fullPath);
        if (folder.IsFile)
        {
            issues.Add(new(StorageFolderIssueCode.IsAFile, IssueSeverity.Error, "A file (not a folder) has this name."));
        }
        else if (!folder.CanRead)
        {
            issues.Add(new(StorageFolderIssueCode.NoAccess, IssueSeverity.Error,
                "The server has no permission to open this folder."));
        }

        if (drive.FreeBytes < minFreeBytes)
        {
            issues.Add(new(StorageFolderIssueCode.NotEnoughSpace, IssueSeverity.Error,
                $"Only {Gigabytes(drive.FreeBytes)} free. The server needs at least {Gigabytes(minFreeBytes)} free to accept photos."));
        }

        // 4. Possible, but maybe not a good idea: the person must confirm.
        if (isSystemDrive)
        {
            issues.Add(new(StorageFolderIssueCode.SystemDrive, IssueSeverity.Warning,
                "This is the system drive. The operating system and other programs use it too; " +
                "if photos fill it up, the computer gets slow. Another drive is better if you have one."));
        }

        switch (drive.Kind)
        {
            case StorageDriveKind.Network:
                issues.Add(new(StorageFolderIssueCode.NetworkDrive, IssueSeverity.Warning,
                    "This is a network drive. Uploads fail when the connection drops, and the server cannot start " +
                    "while the other computer is off. A disk of this computer is better."));
                break;
            case StorageDriveKind.Removable:
                issues.Add(new(StorageFolderIssueCode.RemovableDrive, IssueSeverity.Warning,
                    "This is a USB drive or memory card. The server cannot start while it is unplugged."));
                break;
        }

        string? suggestedPath = null;
        var isDriveRoot = SamePath(fullPath, drive.RootPath);
        if (isDriveRoot)
        {
            suggestedPath = Path.Combine(drive.RootPath, SuggestedFolderName);
            issues.Add(new(StorageFolderIssueCode.DriveRoot, IssueSeverity.Warning,
                $"This is the top of the drive. A folder of its own is tidier, for example {suggestedPath}."));
        }

        if (folder.HasLibrary)
        {
            issues.Add(new(StorageFolderIssueCode.ExistingLibrary, IssueSeverity.Info,
                "This folder already holds a PhotoLibrary library. Its accounts and photos will be used, and you log in with an existing account."));
        }
        else if (folder.Exists && folder.CanRead && !folder.IsEmpty && !isDriveRoot)
        {
            issues.Add(new(StorageFolderIssueCode.NotEmpty, IssueSeverity.Warning,
                "This folder is not empty. The server adds its own folders next to the files that are already there; " +
                "it does not change them. An empty folder is tidier."));
        }

        return new StorageFolderReport(fullPath, issues, drive.FreeBytes, drive.TotalBytes, drive.Kind, isSystemDrive, suggestedPath);
    }

    /// <summary>
    /// The drive that holds <paramref name="fullPath"/>: the one with the longest root that the path starts with
    /// (on Linux "/mnt/usb/photos" is on "/mnt/usb", not on "/").
    /// </summary>
    public static DriveFacts? FindDrive(string fullPath, IEnumerable<DriveFacts> drives) =>
        drives
            .Where(drive => IsInside(fullPath, drive.RootPath))
            .OrderByDescending(drive => Path.TrimEndingDirectorySeparator(drive.RootPath).Length)
            .FirstOrDefault();

    /// <summary>"12.3 GB": bytes shown with one decimal (1 GB = 1024 × 1024 × 1024 bytes, as Windows shows it).</summary>
    public static string Gigabytes(long bytes) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):0.0} GB");

    private static bool IsInside(string fullPath, string root)
    {
        // "D:\" and "/" already end with a separator; "/mnt/usb" gets one, so "/mnt/usb2" is not inside it.
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return SamePath(fullPath, root) || fullPath.StartsWith(rootWithSeparator, PathComparison);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), PathComparison);

    /// <summary>Windows paths ignore upper/lower case (D:\Photos = d:\photos); Linux paths do not.</summary>
    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static StorageFolderReport Refused(
        string path, StorageFolderIssueCode code, string message, DriveFacts? drive = null, bool isSystemDrive = false) =>
        new(path, [new StorageFolderIssue(code, IssueSeverity.Error, message)],
            drive?.IsReady == true ? drive.FreeBytes : null,
            drive?.IsReady == true ? drive.TotalBytes : null,
            drive?.Kind, isSystemDrive, SuggestedPath: null);
}
