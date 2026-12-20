using Microsoft.Data.Sqlite;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Data;

/// <summary>
/// Copies the database to <c>backups/db/</c> before the migrations run (docs/plan.md, "Updates"), so a bad
/// migration can be undone by putting the copy back. Uses SQLite's own online backup, which is safe while the
/// file is open. Keeps the newest few copies.
/// </summary>
public static class DatabaseBackup
{
    /// <summary>How many copies stay in the folder.</summary>
    public const int KeepCount = 7;

    public const string FilePrefix = "library-";

    /// <summary>
    /// Makes one copy. Does nothing (returns null) when there is no database yet (a new library). If the copy
    /// cannot be made, this throws: a migration must not run without its safety copy.
    /// </summary>
    public static async Task<string?> CreateAsync(StorageLayout layout, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (!File.Exists(layout.DatabaseFile))
        {
            return null;
        }

        Directory.CreateDirectory(layout.BackupsDb);
        var target = NewFileName(layout.BackupsDb, nowUtc);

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

        RemoveOldCopies(layout.BackupsDb);
        return target;
    }

    private static string NewFileName(string folder, DateTime nowUtc)
    {
        var baseName = FilePrefix + nowUtc.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var path = Path.Combine(folder, baseName + ".db");
        for (var number = 2; File.Exists(path); number++)
        {
            path = Path.Combine(folder, $"{baseName}-{number}.db"); // two starts in the same second
        }

        return path;
    }

    private static void RemoveOldCopies(string folder)
    {
        // The names start with the date, so the name order is the age order (a "-2" copy sorts after its original).
        var old = Directory.GetFiles(folder, FilePrefix + "*.db")
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Skip(KeepCount);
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
            // An old copy that cannot be deleted now is deleted at a later start.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
