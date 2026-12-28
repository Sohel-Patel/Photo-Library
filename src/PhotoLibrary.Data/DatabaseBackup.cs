using Microsoft.Data.Sqlite;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Data;

/// <summary>
/// Copies the database to <c>backups/db/</c>. Uses SQLite's own online backup, which is safe while the file is open.
/// There are two kinds of copies, with their own names, and each kind keeps its own newest few. So many restarts
/// in one day never push out the daily copies, and the daily copies never push out the copy from before an update:
/// <list type="bullet">
/// <item><c>library-*.db</c>: made at every start, before the migrations run, so a bad migration can be undone;</item>
/// <item><c>daily-*.db</c>: made once a day while the server runs (a server can run for weeks without a restart).</item>
/// </list>
/// </summary>
public static class DatabaseBackup
{
    /// <summary>How many start copies stay in the folder.</summary>
    public const int KeepCount = 7;

    public const string FilePrefix = "library-";

    public const string DailyFilePrefix = "daily-";

    /// <summary>
    /// Makes the start copy. Does nothing (returns null) when there is no database yet (a new library). If the copy
    /// cannot be made, this throws: a migration must not run without its safety copy.
    /// </summary>
    public static Task<string?> CreateAsync(StorageLayout layout, DateTime nowUtc, CancellationToken cancellationToken) =>
        CopyAsync(layout, FilePrefix, KeepCount, nowUtc, cancellationToken);

    /// <summary>
    /// Makes the daily copy and keeps the newest <paramref name="keepCount"/> daily ones. Null: there is no database file.
    /// Throws when the copy cannot be made; older copies are then all still there.
    /// </summary>
    public static Task<string?> CreateDailyAsync(StorageLayout layout, int keepCount, DateTime nowUtc, CancellationToken cancellationToken) =>
        CopyAsync(layout, DailyFilePrefix, keepCount, nowUtc, cancellationToken);

    private static async Task<string?> CopyAsync(
        StorageLayout layout, string prefix, int keepCount, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (!File.Exists(layout.DatabaseFile))
        {
            return null;
        }

        Directory.CreateDirectory(layout.BackupsDb);
        var target = NewFileName(layout.BackupsDb, prefix, nowUtc);

        try
        {
            await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = layout.DatabaseFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()))
            await using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = target,
                Pooling = false,
            }.ToString()))
            {
                await source.OpenAsync(cancellationToken);
                await destination.OpenAsync(cancellationToken);
                source.BackupDatabase(destination);
            }
        }
        catch
        {
            TryDelete(target); // never leave half a copy that looks like a good one
            throw;
        }

        RemoveOldCopies(layout.BackupsDb, prefix, keepCount);
        return target;
    }

    private static string NewFileName(string folder, string prefix, DateTime nowUtc)
    {
        var baseName = prefix + nowUtc.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var path = Path.Combine(folder, baseName + ".db");
        for (var number = 2; File.Exists(path); number++)
        {
            path = Path.Combine(folder, $"{baseName}-{number}.db"); // two copies in the same second
        }

        return path;
    }

    private static void RemoveOldCopies(string folder, string prefix, int keepCount)
    {
        // The names start with the date, so the name order is the age order (a "-2" copy sorts after its original).
        var old = Directory.GetFiles(folder, prefix + "*.db")
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Skip(keepCount);
        foreach (var file in old)
        {
            TryDelete(file);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // An old copy that cannot be deleted now is deleted after a later copy.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
