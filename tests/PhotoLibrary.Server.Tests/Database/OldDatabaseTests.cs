using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Tests.Database;

/// <summary>
/// An old 0.1.0 database (a real file made by the 0.1.0 migrations, checked in) is migrated to the newest shape:
/// no row may be lost or changed. The tests always work on a COPY.
/// </summary>
public sealed class OldDatabaseTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

    public OldDatabaseTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        PhotoLibrary.Core.Tests.TempFolder.DeleteWithRetries(_folder);
    }

    /// <summary>The columns of the 0.1.0 tables, per table. Only these are compared after the migration.</summary>
    private static readonly string[] OldTables =
        ["AspNetRoles", "AspNetUsers", "AspNetUserRoles", "Devices", "RefreshTokens", "PairingCodes", "Assets", "DeletedFingerprints", "ServerSettings"];

    /// <summary>The columns that 4.6a adds. They must be empty for every old row.</summary>
    private static readonly (string Table, string Column)[] NewColumns =
        [("AspNetUsers", "DisabledAtUtc"), ("AspNetUsers", "SignedOutAtUtc"), ("AspNetUsers", "CreatedAtUtc"), ("Devices", "LastSeenUtc")];

    [Fact]
    public async Task TheCheckedInFile_IsReallyMadeByTheOldMigrations()
    {
        var file = CopyOfOldFile();

        var applied = await ReadColumn(file, "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId");

        Assert.Equal(OldDatabaseMaker.LastOldMigration, applied[^1]);
        Assert.DoesNotContain(applied, id => id.EndsWith("AddFamilyAccounts", StringComparison.Ordinal));
        Assert.Empty(await ReadColumn(file, "SELECT name FROM sqlite_master WHERE name = 'Invites'"));
    }

    [Fact]
    public async Task OldDatabase_KeepsEveryRowAfterTheMigration()
    {
        var file = CopyOfOldFile();
        var before = await DumpOldTables(file);
        Assert.All(OldTables, table => Assert.NotEmpty(before[table])); // the old file really has rows in every table

        await MigrateToNewestAsync(file);

        var after = await DumpOldTables(file, columnsFrom: before);
        foreach (var table in OldTables)
        {
            Assert.Equal(before[table], after[table]);
        }
    }

    [Fact]
    public async Task OldDatabase_NewColumnsAreEmpty()
    {
        var file = CopyOfOldFile();

        await MigrateToNewestAsync(file);

        foreach (var (table, column) in NewColumns)
        {
            var filled = await ReadColumn(file, $"SELECT COUNT(*) FROM {table} WHERE {column} IS NOT NULL");
            Assert.Equal("0", filled.Single());
            var rows = await ReadColumn(file, $"SELECT COUNT(*) FROM {table}");
            Assert.NotEqual("0", rows.Single()); // the column was tested on real rows, not on an empty table
        }

        Assert.Equal("0", (await ReadColumn(file, "SELECT COUNT(*) FROM Invites")).Single());
    }

    [Fact]
    public async Task OldDatabase_GetsTheRecoveryColumns_AsEmpty()
    {
        // Task 4.10: every old account has no recovery code and no wrong tries after the update.
        var file = CopyOfOldFile();

        await MigrateToNewestAsync(file);

        Assert.Equal("0", (await ReadColumn(file,
            "SELECT COUNT(*) FROM AspNetUsers WHERE RecoveryCodeHash IS NOT NULL OR RecoveryCodeCreatedAtUtc IS NOT NULL OR RecoveryLockoutEndUtc IS NOT NULL OR RecoveryFailedCount <> 0")).Single());
        Assert.NotEqual("0", (await ReadColumn(file, "SELECT COUNT(*) FROM AspNetUsers")).Single());
    }

    [Fact]
    public async Task OldDatabase_CanBeMigratedTwice_WithoutChange()
    {
        var file = CopyOfOldFile();
        await MigrateToNewestAsync(file);
        var first = await DumpOldTables(file);

        await MigrateToNewestAsync(file);

        Assert.Equal(first["AspNetUsers"], (await DumpOldTables(file))["AspNetUsers"]);
    }

    /// <summary>Copies the checked-in file, so the original is never touched.</summary>
    private string CopyOfOldFile()
    {
        Assert.True(File.Exists(OldDatabaseMaker.CheckedInFile), "TestData/library-0.1.0.db is missing (see OldDatabaseFileMaker)");
        var copy = Path.Combine(_folder, $"{Guid.NewGuid():N}.db");
        File.Copy(OldDatabaseMaker.CheckedInFile, copy);
        return copy;
    }

    private static async Task MigrateToNewestAsync(string file)
    {
        var options = new DbContextOptionsBuilder<PhotoLibraryDbContext>().UseSqlite(OldDatabaseMaker.ConnectionString(file)).Options;
        await using var db = new PhotoLibraryDbContext(options);
        await DatabaseInitializer.InitializeAsync(db, CancellationToken.None);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// Every row of every old table as text, in a fixed order. With <paramref name="columnsFrom"/>, only the columns
    /// that the old file had (the migrated file has more).
    /// </summary>
    private static async Task<Dictionary<string, List<string>>> DumpOldTables(string file, Dictionary<string, List<string>>? columnsFrom = null)
    {
        var result = new Dictionary<string, List<string>>();
        await using var connection = new SqliteConnection(OldDatabaseMaker.ConnectionString(file));
        await connection.OpenAsync();
        foreach (var table in OldTables)
        {
            var columns = columnsFrom is null ? await OldColumnsOf(connection, table) : OldColumnsFromHeader(columnsFrom[table]);
            var rows = new List<string> { "COLUMNS: " + string.Join(",", columns) };
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {string.Join(",", columns.Select(c => $"\"{c}\""))} FROM \"{table}\" ORDER BY {string.Join(",", columns.Select(c => $"\"{c}\""))}";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "<null>" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
            }

            result[table] = rows;
        }

        return result;
    }

    private static List<string> OldColumnsFromHeader(List<string> dump) => dump[0]["COLUMNS: ".Length..].Split(',').ToList();

    private static async Task<List<string>> OldColumnsOf(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM pragma_table_info('{table}') ORDER BY cid";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static async Task<List<string>> ReadColumn(string file, string sql)
    {
        await using var connection = new SqliteConnection(OldDatabaseMaker.ConnectionString(file));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? "");
        }

        return values;
    }
}

/// <summary>
/// Makes <c>TestData/library-0.1.0.db</c> in the SOURCE folder. Run it once with <c>PL_MAKE_OLD_DB=1</c>; the result is checked in.
/// Without the variable it does nothing.
/// </summary>
public sealed class OldDatabaseFileMaker
{
    [Fact]
    public async Task MakeTheOldDatabaseFile_OnlyWhenAsked()
    {
        if (Environment.GetEnvironmentVariable("PL_MAKE_OLD_DB") != "1")
        {
            return;
        }

        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        var target = Path.Combine(folder.FullName, "tests", "PhotoLibrary.Server.Tests", "TestData", "library-0.1.0.db");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await OldDatabaseMaker.MakeAsync(target);
    }
}
