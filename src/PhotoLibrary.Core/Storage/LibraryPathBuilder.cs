using System.Globalization;

namespace PhotoLibrary.Core.Storage;

/// <summary>
/// Decides where an original goes: StorageRoot/library/&lt;user&gt;/&lt;yyyy&gt;/&lt;MM&gt;/&lt;file&gt;.
/// The server always builds the path here; the client's file name is only used (made safe)
/// as the file name, never to choose a folder.
/// </summary>
/// <remarks>
/// This class only reads the disk; it never creates folders or files.
/// Two uploads at the same moment could both get the same free name. The code that moves the
/// file into the library must move it with overwrite: false and ask for a new path if that fails.
/// </remarks>
public sealed class LibraryPathBuilder
{
    private readonly StorageLayout _layout;

    public LibraryPathBuilder(StorageLayout layout)
    {
        _layout = layout;
    }

    /// <summary>
    /// The folder for one user and one month, for example library/suhel/2026/12.
    /// Uses the local time the photo was taken, so a photo from 31 December 23:30 stays in December.
    /// </summary>
    public string GetMonthFolder(string userName, DateTime takenAtLocal)
    {
        return Path.Combine(
            _layout.Library,
            SafeName.ToFolderName(userName),
            takenAtLocal.ToString("yyyy", CultureInfo.InvariantCulture),
            takenAtLocal.ToString("MM", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// A free path for a new original. If the name is already used in that month folder,
    /// " (1)", " (2)" and so on is added before the extension: IMG.jpg becomes IMG (1).jpg.
    /// Upper and lower case count as the same name, so the library also works on Windows.
    /// </summary>
    public LibraryFilePath GetAvailableFilePath(
        string userName, DateTime takenAtLocal, string clientFileName, CancellationToken cancellationToken)
    {
        var monthFolder = GetMonthFolder(userName, takenAtLocal);
        var fileName = SafeName.ToFileName(clientFileName);
        var (baseName, extension) = SafeName.SplitExtension(fileName);

        var usedNames = ReadUsedNames(monthFolder);

        var candidate = fileName;
        for (var number = 1; usedNames.Contains(candidate); number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            candidate = $"{baseName} ({number}){extension}";
        }

        cancellationToken.ThrowIfCancellationRequested();

        var fullPath = Path.GetFullPath(Path.Combine(monthFolder, candidate));

        // Extra safety: the file must be directly inside the month folder.
        if (!string.Equals(Path.GetDirectoryName(fullPath), monthFolder, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The path '{fullPath}' is outside the folder '{monthFolder}'.");
        }

        var relativePath = Path.GetRelativePath(_layout.Root, fullPath).Replace('\\', '/');
        return new LibraryFilePath(fullPath, relativePath);
    }

    /// <summary>All file and folder names in the month folder, read once. Empty if the folder does not exist yet.</summary>
    private static HashSet<string> ReadUsedNames(string monthFolder)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(monthFolder))
        {
            return names;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(monthFolder))
        {
            names.Add(Path.GetFileName(entry));
        }

        return names;
    }
}
