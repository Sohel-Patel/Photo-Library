using Microsoft.Data.Sqlite;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Database;

/// <summary>The safety copy of the database that is made at every start, BEFORE the migrations run.</summary>
public sealed class DatabaseBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        PhotoLibrary.Core.Tests.TempFolder.DeleteWithRetries(_root);
    }

    [Fact]
    public async Task DatabaseBackup_IsMadeBeforeTheMigrationRuns()
    {
        var layout = new StorageLayout(_root);
        Directory.CreateDirectory(layout.Data);
        File.Copy(OldDatabaseMaker.CheckedInFile, layout.DatabaseFile);

        await using (var server = new ApiTestServer(storageRoot: _root))
        {
            // The live database has the new table now (the migration ran) ...
            Assert.Equal("Invites", await FirstValue(layout.DatabaseFile, "SELECT name FROM sqlite_master WHERE name = 'Invites'"));
        }

        // ... and the copy is the OLD database: same rows, no new table, the old last migration.
        var copy = Assert.Single(Directory.GetFiles(layout.BackupsDb, "library-*.db"));
        Assert.Equal("", await FirstValue(copy, "SELECT name FROM sqlite_master WHERE name = 'Invites'"));
        Assert.Equal(OldDatabaseMaker.LastOldMigration, await FirstValue(copy, "SELECT MAX(MigrationId) FROM __EFMigrationsHistory"));
        Assert.Equal("2", await FirstValue(copy, "SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal("2", await FirstValue(copy, "SELECT COUNT(*) FROM Assets"));
    }

    [Fact]
    public async Task NewLibrary_HasNoDatabaseYet_SoNoCopyIsMade()
    {
        var layout = new StorageLayout(_root);
        Directory.CreateDirectory(layout.BackupsDb);

        var made = await DatabaseBackup.CreateAsync(layout, DateTime.UtcNow, CancellationToken.None);

        Assert.Null(made);
        Assert.Empty(Directory.GetFiles(layout.BackupsDb));
    }

    [Fact]
    public async Task OnlyTheNewestSevenCopiesStay()
    {
        var layout = new StorageLayout(_root);
        Directory.CreateDirectory(layout.Data);
        File.Copy(OldDatabaseMaker.CheckedInFile, layout.DatabaseFile);
        var start = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

        for (var day = 0; day < 10; day++)
        {
            await DatabaseBackup.CreateAsync(layout, start.AddDays(day), CancellationToken.None);
        }

        var names = Directory.GetFiles(layout.BackupsDb).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(7, names.Count);
        Assert.Equal("library-20261204-080000.db", names[0]); // days 4 to 10 stay
        Assert.Equal("library-20261210-080000.db", names[^1]);
    }

    [Fact]
    public async Task TwoStartsInTheSameSecond_MakeTwoCopies()
    {
        var layout = new StorageLayout(_root);
        Directory.CreateDirectory(layout.Data);
        File.Copy(OldDatabaseMaker.CheckedInFile, layout.DatabaseFile);
        var moment = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

        await DatabaseBackup.CreateAsync(layout, moment, CancellationToken.None);
        await DatabaseBackup.CreateAsync(layout, moment, CancellationToken.None);

        Assert.Equal(2, Directory.GetFiles(layout.BackupsDb).Length);
    }

    [Fact]
    public async Task TheCopy_IsAGoodDatabase_AndTheOriginalIsNotChanged()
    {
        var layout = new StorageLayout(_root);
        Directory.CreateDirectory(layout.Data);
        File.Copy(OldDatabaseMaker.CheckedInFile, layout.DatabaseFile);
        var before = File.ReadAllBytes(layout.DatabaseFile);

        var copy = await DatabaseBackup.CreateAsync(layout, DateTime.UtcNow, CancellationToken.None);

        Assert.Equal("ok", await FirstValue(copy!, "PRAGMA integrity_check"));
        Assert.Equal(before, File.ReadAllBytes(layout.DatabaseFile));
    }

    private static async Task<string> FirstValue(string file, string sql)
    {
        await using var connection = new SqliteConnection(OldDatabaseMaker.ConnectionString(file));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }
}
