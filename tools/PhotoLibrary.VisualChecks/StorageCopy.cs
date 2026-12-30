using Microsoft.Data.Sqlite;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// The temporary folder of a check's own server, with a COPY of the dev library in it: check 2.4's Release server
/// (<c>2.4-&lt;id&gt;</c>) and check 2.6's servers (<c>2.6-&lt;id&gt;</c>, where things are deleted). Such a server never
/// opens <c>.devdata</c> itself: a second server on the same folder would run its own startup check, thumbnail job,
/// upload clean-up and trash purge there. The copy is thrown away at the end.
/// <code>
/// &lt;DefaultParent&gt;\2.4-&lt;id&gt;\   (or 2.6-&lt;id&gt;, 2.7-&lt;id&gt;)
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
    /// <summary>The name of the folder that holds every temp folder of the visual checks (see <see cref="DefaultParent"/>).</summary>
    public const string ParentFolderName = "PhotoLibrary.VisualChecks";

    /// <summary>The prefix of check 2.4's folders (a Release server on a copy).</summary>
    public const string PrefixOfCheck24 = "2.4-";

    /// <summary>The prefix of check 2.6's folders (a server on a copy, where items are deleted).</summary>
    public const string PrefixOfCheck26 = "2.6-";

    /// <summary>The prefix of check 2.7's folder (one server without FFmpeg, then one with FFmpeg, on the same copy).</summary>
    public const string PrefixOfCheck27 = "2.7-";

    /// <summary>The prefix of check 3.2's folders (a server on a copy, and a second small server with its own id; the phone connects to them).</summary>
    public const string PrefixOfCheck32 = "3.2-";

    /// <summary>The prefix of check 3.3's folder (a small new library for the trash part; the phone connects to its server).</summary>
    public const string PrefixOfCheck33 = "3.3-";

    /// <summary>The prefix of check 3.4's folder (a small new library whose server is stopped and started again while the phone watches).</summary>
    public const string PrefixOfCheck34 = "3.4-";

    /// <summary>Folder prefix of check 3.R (every screen size) and 3.R-web: its own small library and its second small server.</summary>
    public const string PrefixOfCheck3R = "3.R-";

    /// <summary>Check 3.7 (the backup engine on the phone): its own small new library; a link go-between and the server are started and stopped while the phone uploads.</summary>
    public const string PrefixOfCheck37 = "3.7-";

    /// <summary>Check 3.8 (backup on the phone: permissions, the real photo list, later the backup runs): its own small new library.</summary>
    public const string PrefixOfCheck38 = "3.8-";

    /// <summary>Check 3.5 (pairing with a QR code): its own small server.</summary>
    public const string PrefixOfCheck35 = "3.5-";

    /// <summary>Check 4.6 (family accounts): its own small server with an admin and three members.</summary>
    public const string PrefixOfCheck46 = "4.6-";

    /// <summary>Check 4.1: the temp config and library of the published exe (Part A) and of the installed service (Part B).</summary>
    public const string PrefixOfCheck41 = "4.1-";

    /// <summary>Check 4.9 Part C: the small servers of the "wrong server is refused" tests on the emulator.</summary>
    public const string PrefixOfCheck49 = "4.9-";

    /// <summary>Check 5.1 (select many photos and delete them): its own small new library.</summary>
    public const string PrefixOfCheck51 = "5.1-";

    /// <summary>Check 5.4 Part A: the small servers of the move from HTTP to HTTPS (also a copied library, and one without its key file).</summary>
    public const string PrefixOfCheck54 = "5.4-";

    /// <summary>The small library of check 5.3 (automatic backup).</summary>
    public const string PrefixOfCheck53 = "5.3-";

    /// <summary>
    /// Every folder this class makes starts with one of these, so a leftover one is easy to find and safe to delete.
    /// The folders of other checks (2.3-...) are never touched.
    /// </summary>
    public static readonly IReadOnlyList<string> KnownPrefixes = [PrefixOfCheck24, PrefixOfCheck26, PrefixOfCheck27, PrefixOfCheck32, PrefixOfCheck33, PrefixOfCheck34, PrefixOfCheck35, PrefixOfCheck37, PrefixOfCheck38, PrefixOfCheck3R, PrefixOfCheck41, PrefixOfCheck46, PrefixOfCheck49, PrefixOfCheck51, PrefixOfCheck53, PrefixOfCheck54];

    // The database inside a storage root (StorageLayout in Core builds the same path; this tool does not reference Core).
    private static readonly string DatabaseRelativePath = Path.Combine("data", "library.db");

    /// <summary>
    /// The "in use" mark of a temp folder (task 3.Rc-1): a file the check that made the folder keeps OPEN with no sharing until it deletes the
    /// folder. Another check (a second run, a run of an older build, another worktree) cannot open it, so it knows the folder is in use and
    /// leaves it alone. Windows closes the file when the process ends in any way, so the folder of a crashed run is a normal leftover again.
    /// </summary>
    public const string InUseFileName = "in-use.lock";

    private FileStream? _inUse;

    private StorageCopy(string folder, string prefix, int files, long bytes, FileStream inUse)
    {
        Folder = folder;
        Prefix = prefix;
        Files = files;
        Bytes = bytes;
        _inUse = inUse;
    }

    // Made FIRST, before anything is copied: from the first moment, no other check may delete this folder. Nobody else may open it for
    // reading or writing (that is how IsInUse knows); FileShare.Delete only lets this same process delete its own folder while it is open.
    private static FileStream MarkInUse(string folder) =>
        new(Path.Combine(folder, InUseFileName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Delete);

    /// <summary>
    /// True while a running process holds the folder's <see cref="InUseFileName"/> open. A folder without the file (made by an older build)
    /// counts as not in use.
    /// </summary>
    public static bool IsInUse(string folder)
    {
        var mark = Path.Combine(folder, InUseFileName);
        if (!File.Exists(mark))
        {
            return false;
        }

        try
        {
            using var probe = new FileStream(mark, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>The temp folder <c>&lt;prefix&gt;&lt;id&gt;</c> (copy, publish output, config file, log).</summary>
    public string Folder { get; }

    /// <summary>"2.4-", "2.6-" or "2.7-".</summary>
    public string Prefix { get; }

    /// <summary>The copied library: the copy server's StorageRoot.</summary>
    public string StorageRoot => Path.Combine(Folder, "storage");

    /// <summary>The copy's database file.</summary>
    public string DatabaseFile => Path.Combine(StorageRoot, DatabaseRelativePath);

    public string PublishFolder => Path.Combine(Folder, "publish");

    public string ConfigFile => Path.Combine(Folder, "config.json");

    /// <summary>The log of the first server on this copy. A second server on the same copy (check 2.7) writes <c>server-2.log</c>.</summary>
    public string LogFile => Path.Combine(Folder, "server.log");

    /// <summary>The log file for the next server that starts on this copy: <c>server.log</c>, then <c>server-2.log</c>, ...</summary>
    public string NextLogFile()
    {
        var file = LogFile;
        for (var n = 2; File.Exists(file); n++)
        {
            file = Path.Combine(Folder, $"server-{n}.log");
        }

        return file;
    }

    /// <summary>How many files were copied (the database counts as one).</summary>
    public int Files { get; }

    /// <summary>How many bytes were copied.</summary>
    public long Bytes { get; }

    /// <summary>Set this environment variable to choose the DRIVE or folder where the copies go (see <see cref="ResolveParent"/>).</summary>
    public const string FolderVariable = "PL_VISUALCHECKS_FOLDER";

    /// <summary>
    /// Where the copies go: <c>&lt;repo&gt;\.local\PhotoLibrary.VisualChecks</c>, inside the repository in its git-ignored
    /// <c>.local</c> folder (owner's rule, 2026-12-20), that is <c>&lt;repo&gt;\.local\PhotoLibrary.VisualChecks</c>.
    /// The copies are several GB, so they stay on the repository's drive, not on the nearly full system drive. Set
    /// <see cref="FolderVariable"/> to put the folder somewhere else. The repository is the one this tool was built in
    /// (never <c>PL_CHECK_REPO_ROOT</c>), see <see cref="LocalFolders"/>.
    /// </summary>
    public static string DefaultParent => DefaultParentValue.Value;

    private static readonly Lazy<string> DefaultParentValue = new(() => ResolveParent(
        Environment.GetEnvironmentVariable(FolderVariable), LocalFolders.RepoRoot));

    /// <summary>
    /// The parent folder of the copies: <c>&lt;overrideFolder&gt;\PhotoLibrary.VisualChecks</c> if an override is given,
    /// else <c>&lt;repoRoot&gt;\.local\PhotoLibrary.VisualChecks</c>.
    /// The last folder is always named <see cref="ParentFolderName"/>: only a folder with that name is ever cleaned up.
    /// </summary>
    public static string ResolveParent(string? overrideFolder, string repoRoot)
    {
        if (!string.IsNullOrWhiteSpace(overrideFolder))
        {
            return Path.Combine(Path.GetFullPath(overrideFolder.Trim()), ParentFolderName);
        }

        return Path.Combine(LocalFolders.RootOf(repoRoot), ParentFolderName);
    }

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
        var inUse = MarkInUse(folder);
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

            return new StorageCopy(folder, prefix, files, bytes, inUse);
        }
        catch
        {
            inUse.Dispose();
            DeleteFolder(folder);
            throw;
        }
    }

    /// <summary>
    /// A new temp folder with an EMPTY <c>storage</c> folder (nothing copied): for the small servers of check 3.2 (A with the
    /// dev user, and the "other server" B). The server fills the folder itself when it starts.
    /// </summary>
    public static StorageCopy CreateEmpty(string parent, string prefix)
    {
        if (!KnownPrefixes.Contains(prefix))
        {
            throw new ArgumentException($"Unknown folder prefix {prefix}.", nameof(prefix));
        }

        var folder = Path.Combine(parent, prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "storage"));
        return new StorageCopy(folder, prefix, 0, 0, MarkInUse(folder));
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

    /// <summary>
    /// Lets go of the "in use" mark without deleting anything: what happens when the check's process ends (crash, Ctrl+C, killed). Only the
    /// tests use it, to make a "leftover of a run that crashed".
    /// </summary>
    internal void LetGoAsIfTheRunEnded()
    {
        _inUse?.Dispose();
        _inUse = null;
    }

    /// <summary>Deletes the whole temp folder (copy, publish output, log). True when it is gone. The "in use" mark is let go first.</summary>
    public bool Delete()
    {
        _inUse?.Dispose();
        _inUse = null;
        return DeleteFolder(Folder);
    }

    /// <summary>
    /// The <c>&lt;prefix&gt;&lt;id&gt;</c> folders in <paramref name="parent"/> that were left behind by a run that ENDED (crashed or killed).
    /// A folder that a running check still uses (its <see cref="InUseFileName"/> is held open) is never listed.
    /// </summary>
    public static IReadOnlyList<string> FindLeftovers(string parent) =>
        Directory.Exists(parent)
            ? Directory.EnumerateDirectories(parent).Where(folder => IsOurFolder(folder) && !IsInUse(folder)).ToList()
            : [];

    /// <summary>Deletes the leftovers of crashed runs, never a folder in use. Returns how many were deleted.</summary>
    public static int DeleteLeftovers(string parent) => FindLeftovers(parent).Count(folder => !IsInUse(folder) && DeleteFolder(folder));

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
