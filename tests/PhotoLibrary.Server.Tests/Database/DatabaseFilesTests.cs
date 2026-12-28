using Microsoft.Data.Sqlite;

namespace PhotoLibrary.Server.Tests.Database;

/// <summary>
/// The cause of the one-time failure of <c>InviteCode_IsNeverStored</c>, made to happen every time: SQLite deletes its extra files
/// between "which files are there?" and "read them".
/// </summary>
public sealed class DatabaseFilesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

    public void Dispose() => PhotoLibrary.Core.Tests.TempFolder.DeleteWithRetries(_folder);

    [Fact]
    public async Task ReadingTheDatabaseFiles_Works_WhenSqliteDeletesTheWalFileInBetween()
    {
        Directory.CreateDirectory(_folder);
        var databaseFile = Path.Combine(_folder, "library.db");
        // Not from the pool, so only this test decides when the connection closes.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databaseFile, Pooling = false }.ToString());
        await connection.OpenAsync();
        await RunAsync(connection, "PRAGMA journal_mode=WAL; CREATE TABLE T (Text TEXT); INSERT INTO T VALUES ('find-this-text');");
        Assert.True(File.Exists(databaseFile + "-wal"));
        Assert.DoesNotContain("find-this-text", await ReadAsync(databaseFile)); // the text is only in the -wal file yet
        var listings = 0;

        var texts = await DatabaseFiles.ReadAllAsync(_folder, afterListing: () =>
        {
            if (++listings == 1)
            {
                connection.Dispose(); // the last connection closes: -wal and -shm are listed but gone now
            }
        });

        Assert.Equal(2, listings); // the first try met a missing file (before the fix this was the failure), the second one worked
        Assert.Equal(["library.db"], texts.Keys);
        Assert.Contains("find-this-text", texts["library.db"]); // the text moved there: reading everything again did not miss it
    }

    private static async Task RunAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ReadAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
