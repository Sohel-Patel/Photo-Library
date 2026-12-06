namespace PhotoLibrary.Core.Storage;

/// <summary>What is at a folder path now. Reading these facts never writes anything.</summary>
/// <param name="IsFile">A file (not a folder) has this name.</param>
/// <param name="Exists">The folder exists.</param>
/// <param name="IsEmpty">The folder has no files and no subfolders (true when it does not exist yet).</param>
/// <param name="HasLibrary">The folder already holds a PhotoLibrary library (it has data/library.db).</param>
/// <param name="CanRead">False when the server has no permission to look inside the folder.</param>
public sealed record FolderFacts(bool IsFile, bool Exists, bool IsEmpty, bool HasLibrary, bool CanRead = true)
{
    /// <summary>A folder that does not exist yet: the server will make it.</summary>
    public static FolderFacts Missing { get; } = new(IsFile: false, Exists: false, IsEmpty: true, HasLibrary: false);

    /// <summary>Reads the facts from the disk. <paramref name="fullPath"/> must be a full path.</summary>
    public static FolderFacts Read(string fullPath)
    {
        if (File.Exists(fullPath))
        {
            return new FolderFacts(IsFile: true, Exists: false, IsEmpty: false, HasLibrary: false);
        }

        if (!Directory.Exists(fullPath))
        {
            return Missing;
        }

        try
        {
            var isEmpty = !Directory.EnumerateFileSystemEntries(fullPath).Any();
            var hasLibrary = File.Exists(new StorageLayout(fullPath).DatabaseFile);
            return new FolderFacts(IsFile: false, Exists: true, isEmpty, hasLibrary);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new FolderFacts(IsFile: false, Exists: true, IsEmpty: false, HasLibrary: false, CanRead: false);
        }
    }
}
