using Microsoft.Data.Sqlite;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// The temporary folder of a check's own server, with a COPY of the dev library in it: check 2.4's Release server
/// (<c>2.4-&lt;id&gt;</c>) and check 2.6's servers (<c>2.6-&lt;id&gt;</c>, where things are deleted). Such a server never
/// opens <c>.devdata</c> itself: a second server on the same folder would run its own startup check, thumbnail job,
/// upload clean-up and trash purge there. The copy is thrown away at the end.
/// <code>
/// %TEMP%\PhotoLibrary.VisualChecks\2.4-&lt;id&gt;\   (or 2.6-&lt;id&gt;)
///   storage\       the copy of .devdata; the database (data\library.db) is copied with SQLite's backup API
///   publish\       the Release build (dotnet publish; check 2.4 only)
///   config.json    the server's own (empty) config file
///   server.log     what the server printed
/// </code>
/// The database is NOT copied as a plain file: while the dev server runs, the file and its -wal / -shm files change
/// during the copy, and the pieces could not fit together. The backup API gives one consistent picture in one file.
/// </summary>
public sealed class StorageCopy
{
    /// <summary>The name of the folder that holds every temp folder of the visual checks (inside %TEMP%).</summary>
    public const string ParentFolderName = "PhotoLibrary.VisualChecks";

    /// <summary>The prefix of check 2.4's folders (a Release server on a copy).</summary>
    public const string PrefixOfCheck24 = "2.4-";

    /// <summary>The prefix of check 2.6's folders (a server on a copy, where items are deleted).</summary>
    public const string PrefixOfCheck26 = "2.6-";

    /// <summary>
    /// Every folder this class makes starts with one of these, so a leftover one is easy to find and safe to delete.
    /// The folders of other checks (2.3-...) are never touched.
    /// </summary>
    public static readonly IReadOnlyList<string> KnownPrefixes = [PrefixOfCheck24, PrefixOfCheck26];

    // The database inside a storage root (StorageLayout in Core builds the same path; this tool does not reference Core).
    private static readonly string DatabaseRelativePath = Path.Combine("data", "library.db");

    private StorageCopy(string folder, string prefix, int files, long bytes)
    {
        Folder = folder;
        Prefix = prefix;
        Files = files;
        Bytes = bytes;
    }

    /// <summary>The temp folder <c>&lt;prefix&gt;&lt;id&gt;</c> (copy, publish output, config file, log).</summary>
    public string Folder { get; }

    /// <summary>"2.4-" or "2.6-".</summary>
    public string Prefix { get; }

    /// <summary>The copied library: the copy server's StorageRoot.</summary>
    public string StorageRoot => Path.Combine(Folder, "storage");

    /// <summary>The copy's database file.</summary>
    public string DatabaseFile => Path.Combine(StorageRoot, DatabaseRelativePath);

    public string PublishFolder => Path.Combine(Folder, "publish");

    public string ConfigFile => Path.Combine(Folder, "config.json");

    public string LogFile => Path.Combine(Folder, "server.log");

    /// <summary>How many files were copied (the database counts as one).</summary>
    public int Files { get; }

    /// <summary>How many bytes were copied.</summary>
    public long Bytes { get; }

    /// <summary>The usual parent folder: %TEMP%\PhotoLibrary.VisualChecks.</summary>
    public static string DefaultParent => Path.Combine(Path.GetTempPath(), ParentFolderName);

    /// <summary>
    /// Makes a new <c>&lt;prefix&gt;&lt;id&gt;</c> folder in <paramref name="parent"/> and copies every file of
    /// <paramref name="source"/> into its <c>storage</c> folder. The source is only read, with sharing allowed,
    /// so a running dev server can keep its files open. The database is copied with SQLite's backup API (one
    /// consistent file, no -wal / -shm). If the copy fails, the new folder is deleted again.
    /// </summary>
    /// <param name="prefix">One of <see cref="KnownPrefixes"/>.</param>
    public static async Task<StorageCopy> CreateAsync(string source, string parent, string prefix, CancellationToken cancellationToken)
    {
        if (!KnownPrefixes.Contains(prefix))
        {
            throw new ArgumentException($"Unknown folder prefix {prefix}.", nameof(prefix));
        }

        if (!Directory.Exists(source))
        {
            throw new VisualCheckException($"The dev library folder {source} does not exist.");
        }

        var folder = Path.Combine(parent, prefix + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(folder, "storage");
        Directory.CreateDirectory(target);
        try
        {
            var files = 0;
            long bytes = 0;
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                if (IsDatabaseSideFile(relative))
                {
                    continue; // the backup writes ONE file that already holds what the -wal file holds
                }

                var destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                if (relative.Equals(DatabaseRelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    CopyDatabase(file, destination);
                    bytes += new FileInfo(destination).Length;
                }
                else
                {
                    // FileShare.ReadWrite | Delete: a running dev server may have the file open.
                    await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    await input.CopyToAsync(output, cancellationToken);
                    bytes += output.Length;
                }

                files++;
            }

            // Empty folders too (uploads\tmp, backups\db, ...): the server expects them, and a copy should look the same.
            foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
            }

            return new StorageCopy(folder, prefix, files, bytes);
        }
        catch
        {
            DeleteFolder(folder);
            throw;
        }
    }

    // library.db-wal, library.db-shm (and a rollback journal): a copy of them would not match the copied database.
    private static bool IsDatabaseSideFile(string relative) =>
        relative.StartsWith(DatabaseRelativePath + "-", StringComparison.OrdinalIgnoreCase);

    // SQLite's online backup: a consistent picture of the database even while another process writes to it.
    // Pooling off: both connections let go of their files when they are closed (the copy is deleted later).
    private static void CopyDatabase(string sourceFile, string destinationFile)
    {
        using var from = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = sourceFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        using var to = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = destinationFile, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        from.Open();
        to.Open();
        from.BackupDatabase(to);
    }

    /// <summary>Deletes the whole temp folder (copy, publish output, log). True when it is gone.</summary>
    public bool Delete() => DeleteFolder(Folder);

    /// <summary>The <c>2.4-&lt;id&gt;</c> and <c>2.6-&lt;id&gt;</c> folders in <paramref name="parent"/>: left behind by a run that crashed.</summary>
    public static IReadOnlyList<string> FindLeftovers(string parent) =>
        Directory.Exists(parent)
            ? Directory.EnumerateDirectories(parent).Where(IsOurFolder).ToList()
            : [];

    /// <summary>Deletes the leftovers of crashed runs. Returns how many were deleted.</summary>
    public static int DeleteLeftovers(string parent) => FindLeftovers(parent).Count(DeleteFolder);

    // Only ever a folder this class made: named <prefix><32 hex characters>, inside a folder named PhotoLibrary.VisualChecks.
    private static bool IsOurFolder(string folder)
    {
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        var name = Path.GetFileName(full);
        var parentName = Path.GetFileName(Path.GetDirectoryName(full));
        return parentName == ParentFolderName
            && KnownPrefixes.Any(prefix => name.Length == prefix.Length + 32
                && name.StartsWith(prefix, StringComparison.Ordinal)
                && Guid.TryParseExact(name[prefix.Length..], "N", out _));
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
