using Microsoft.EntityFrameworkCore;

namespace PhotoLibrary.Data;

public static class DatabaseInitializer
{
    /// <summary>
    /// Creates the database if it does not exist, applies any new migrations,
    /// and turns on WAL mode. Safe to run on every start.
    /// </summary>
    public static async Task InitializeAsync(PhotoLibraryDbContext db, CancellationToken cancellationToken)
    {
        await db.Database.MigrateAsync(cancellationToken);

        // WAL (write-ahead log): reading and writing can happen at the same time, and a crash
        // or power cut does not corrupt the database. SQLite saves this setting in the file.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
    }
}
