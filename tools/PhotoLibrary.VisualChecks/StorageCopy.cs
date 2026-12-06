namespace PhotoLibrary.VisualChecks;

/// <summary>
/// The temporary folder of check 2.4's Release server, with a COPY of the dev library in it. The Release server never
/// opens <c>.devdata</c> itself: a second server on the same folder would run its own startup check, thumbnail job
/// and upload clean-up there. The copy is thrown away at the end.
/// <code>
/// %TEMP%\PhotoLibrary.VisualChecks\2.4-&lt;id&gt;\
///   storage\       the copy of .devdata, with data\library.db AND its -wal and -shm files
///   publish\       the Release build (dotnet publish)
///   config.json    the Release server's own (empty) config file
///   server.log     what the Release server printed
/// </code>
/// </summary>
public sealed class StorageCopy
{
    /// <summary>The name of the folder that holds every temp folder of the visual checks (inside %TEMP%).</summary>
    public const string ParentFolderName = "PhotoLibrary.VisualChecks";

    /// <summary>Every folder of this kind starts with this, so a leftover one is easy to find and safe to delete.</summary>
    public const string FolderPrefix = "2.4-";

    private StorageCopy(string folder, int files, long bytes)
    {
        Folder = folder;
        Files = files;
        Bytes = bytes;
    }

    /// <summary>The temp folder <c>2.4-&lt;id&gt;</c> (copy, publish output, config file, log).</summary>
    public string Folder { get; }

    /// <summary>The copied library: the Release server's StorageRoot.</summary>
    public string StorageRoot => Path.Combine(Folder, "storage");

    public string PublishFolder => Path.Combine(Folder, "publish");

    public string ConfigFile => Path.Combine(Folder, "config.json");

    public string LogFile => Path.Combine(Folder, "server.log");

    /// <summary>How many files were copied.</summary>
    public int Files { get; }

    /// <summary>How many bytes were copied.</summary>
    public long Bytes { get; }

    /// <summary>The usual parent folder: %TEMP%\PhotoLibrary.VisualChecks.</summary>
    public static string DefaultParent => Path.Combine(Path.GetTempPath(), ParentFolderName);

    /// <summary>
    /// Makes a new <c>2.4-&lt;id&gt;</c> folder in <paramref name="parent"/> and copies every file of
    /// <paramref name="source"/> into its <c>storage</c> folder. The source is only read, with sharing allowed,
    /// so a running dev server can keep its database open. If the copy fails, the new folder is deleted again.
    /// </summary>
    public static async Task<StorageCopy> CreateAsync(string source, string parent, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(source))
        {
            throw new VisualCheckException($"The dev library folder {source} does not exist.");
        }

        var folder = Path.Combine(parent, FolderPrefix + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(folder, "storage");
        Directory.CreateDirectory(target);
        try
        {
            var files = 0;
            long bytes = 0;
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                // FileShare.ReadWrite | Delete: the dev server may have the database (and its WAL files) open.
                await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await input.CopyToAsync(output, cancellationToken);
                files++;
                bytes += output.Length;
            }

            // Empty folders too (uploads\tmp, backups\db, ...): the server expects them, and a copy should look the same.
            foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
            }

            return new StorageCopy(folder, files, bytes);
        }
        catch
        {
            DeleteFolder(folder);
            throw;
        }
    }

    /// <summary>Deletes the whole temp folder (copy, publish output, log). True when it is gone.</summary>
    public bool Delete() => DeleteFolder(Folder);

    /// <summary>The <c>2.4-&lt;id&gt;</c> folders in <paramref name="parent"/>: left behind by a run that crashed.</summary>
    public static IReadOnlyList<string> FindLeftovers(string parent) =>
        Directory.Exists(parent)
            ? Directory.EnumerateDirectories(parent, FolderPrefix + "*").Where(IsOurFolder).ToList()
            : [];

    /// <summary>Deletes the leftovers of crashed runs. Returns how many were deleted.</summary>
    public static int DeleteLeftovers(string parent) => FindLeftovers(parent).Count(DeleteFolder);

    // Only ever a folder this class made: named 2.4-<32 hex characters>, inside a folder named PhotoLibrary.VisualChecks.
    private static bool IsOurFolder(string folder)
    {
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        var name = Path.GetFileName(full);
        var parentName = Path.GetFileName(Path.GetDirectoryName(full));
        return parentName == ParentFolderName
            && name.StartsWith(FolderPrefix, StringComparison.Ordinal)
            && name.Length == FolderPrefix.Length + 32
            && Guid.TryParseExact(name[FolderPrefix.Length..], "N", out _);
    }

    private static bool DeleteFolder(string folder)
    {
        if (!IsOurFolder(folder))
        {
            return false;
        }

        // A file may be released a moment after the server process ended.
        for (var attempt = 1; attempt <= 10 && Directory.Exists(folder); attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(300);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        return !Directory.Exists(folder);
    }
}
