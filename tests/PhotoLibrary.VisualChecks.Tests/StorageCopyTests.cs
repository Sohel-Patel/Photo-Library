using Microsoft.Data.Sqlite;
using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// The temp copy of the dev library for the checks that run their own server (2.4, 2.6). Each test uses its own
/// made-up "library" and its own parent folder in %TEMP% (never the real .devdata, never the real temp folder of the checks).
/// </summary>
public sealed class StorageCopyTests : IDisposable
{
    private readonly string _testFolder = Path.Combine(Path.GetTempPath(), "pl-storagecopy-tests-" + Guid.NewGuid().ToString("N"));

    // The "dev server": keeps the database open, with a row that is only in the -wal file (not in the main file yet).
    private SqliteConnection? _devServerConnection;

    private string Source => Path.Combine(_testFolder, "source");

    // Named like the real one, so StorageCopy agrees to delete folders in it.
    private string Parent => Path.Combine(_testFolder, StorageCopy.ParentFolderName);

    public StorageCopyTests()
    {
        Directory.CreateDirectory(Path.Combine(Source, "data"));
        _devServerConnection = OpenDatabase(Path.Combine(Source, "data", "library.db"));
        Run(_devServerConnection, "PRAGMA journal_mode = WAL");
        Run(_devServerConnection, "PRAGMA wal_autocheckpoint = 0"); // the new row stays in the -wal file, as on a busy server
        Run(_devServerConnection, "CREATE TABLE Photos (Name TEXT)");
        Run(_devServerConnection, "INSERT INTO Photos VALUES ('IMG_1.jpg')");
        Run(_devServerConnection, "INSERT INTO Photos VALUES ('IMG_2.jpg')");

        Write("data/jwt-signing.key", "key");
        Write("library/suhel/2026/12/IMG_1.jpg", "photo");
        Directory.CreateDirectory(Path.Combine(Source, "uploads", "tmp")); // an empty folder
    }

    [Fact]
    public async Task StorageCopy_CopiesTheDatabaseWhileTheServerHasItOpen()
    {
        Assert.True(File.Exists(Path.Combine(Source, "data", "library.db-wal"))); // the test really has a -wal file

        var copy = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck26, CancellationToken.None);

        Assert.Equal(["IMG_1.jpg", "IMG_2.jpg"], ReadPhotoNames(copy.DatabaseFile)); // the rows that were only in the -wal file, too
        Assert.Equal("photo", File.ReadAllText(Path.Combine(copy.StorageRoot, "library/suhel/2026/12/IMG_1.jpg")));
        Assert.Equal("key", File.ReadAllText(Path.Combine(copy.StorageRoot, "data/jwt-signing.key")));
        Assert.True(Directory.Exists(Path.Combine(copy.StorageRoot, "uploads", "tmp")));
        Assert.Equal(3, copy.Files); // database, key, photo
    }

    [Fact]
    public async Task StorageCopy_DoesNotCopyTheWalAndShmFiles()
    {
        var copy = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck26, CancellationToken.None);

        Assert.False(File.Exists(copy.DatabaseFile + "-wal"));
        Assert.False(File.Exists(copy.DatabaseFile + "-shm"));
    }

    [Fact]
    public async Task StorageCopy_ChangingTheCopy_DoesNotChangeTheOriginal()
    {
        var copy = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck26, CancellationToken.None);
        using (var connection = OpenDatabase(copy.DatabaseFile))
        {
            Run(connection, "DELETE FROM Photos");
        }

        File.Delete(Path.Combine(copy.StorageRoot, "library/suhel/2026/12/IMG_1.jpg"));

        Assert.Equal(["IMG_1.jpg", "IMG_2.jpg"], ReadPhotoNames(Path.Combine(Source, "data", "library.db")));
        Assert.True(File.Exists(Path.Combine(Source, "library/suhel/2026/12/IMG_1.jpg")));
    }

    [Fact]
    public async Task StorageCopy_ChangesNothingInTheOriginalFiles()
    {
        var before = DescribeLibrary();

        var copy = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck24, CancellationToken.None);
        copy.Delete();

        Assert.Equal(before, DescribeLibrary());
    }

    [Fact]
    public async Task StorageCopy_DeleteRemovesTheWholeFolder()
    {
        var copy = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck24, CancellationToken.None);
        Directory.CreateDirectory(copy.PublishFolder);
        File.WriteAllText(Path.Combine(copy.PublishFolder, "PhotoLibrary.Server.dll"), "build");

        Assert.True(copy.Delete());

        Assert.False(Directory.Exists(copy.Folder));
        Assert.True(File.Exists(Path.Combine(Source, "data", "library.db"))); // the original is still there
    }

    [Fact]
    public async Task StorageCopy_FolderNameStartsWithThePrefixOfTheCheck()
    {
        var copy24 = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck24, CancellationToken.None);
        var copy26 = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck26, CancellationToken.None);

        Assert.StartsWith("2.4-", Path.GetFileName(copy24.Folder));
        Assert.StartsWith("2.6-", Path.GetFileName(copy26.Folder));
    }

    [Fact]
    public async Task StorageCopy_RefusesAPrefixOfAnotherCheck()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => StorageCopy.CreateAsync(Source, Parent, "2.3-", CancellationToken.None));
    }

    [Fact]
    public async Task StorageCopy_DeletesOnlyItsOwnFolders()
    {
        var own24 = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck24, CancellationToken.None);
        var own26 = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck26, CancellationToken.None);
        own24.LetGoAsIfTheRunEnded(); // leftovers of runs that crashed
        own26.LetGoAsIfTheRunEnded();
        var wizardFolder = Path.Combine(Parent, "2.3-" + Guid.NewGuid().ToString("N"));      // another check's folder
        var strangeName = Path.Combine(Parent, "2.4-not-ours");                                // a name we never make
        var otherPlace = Path.Combine(_testFolder, "elsewhere", "2.6-" + Guid.NewGuid().ToString("N")); // right name, wrong parent
        Directory.CreateDirectory(wizardFolder);
        Directory.CreateDirectory(strangeName);
        Directory.CreateDirectory(otherPlace);

        Assert.Equal([own24.Folder, own26.Folder], StorageCopy.FindLeftovers(Parent).Order().ToList());
        Assert.Equal(2, StorageCopy.DeleteLeftovers(Parent));

        Assert.False(Directory.Exists(own24.Folder));
        Assert.False(Directory.Exists(own26.Folder));
        Assert.True(Directory.Exists(wizardFolder));
        Assert.True(Directory.Exists(strangeName));
        Assert.True(Directory.Exists(otherPlace));
        Assert.Empty(StorageCopy.FindLeftovers(Path.Combine(_testFolder, "elsewhere")));
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(Source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static SqliteConnection OpenDatabase(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static void Run(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<string> ReadPhotoNames(string databaseFile)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name FROM Photos ORDER BY Name";
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    // Names, sizes and times of the plain files of the "library" (the database files change while the "server" runs).
    private string DescribeLibrary() => string.Join("\n",
        Directory.EnumerateFiles(Source, "*", SearchOption.AllDirectories)
            .Where(path => !Path.GetFileName(path).StartsWith("library.db", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => $"{path}|{File.ReadAllText(path)}|{File.GetLastWriteTimeUtc(path).Ticks}"));

    public void Dispose()
    {
        _devServerConnection?.Dispose();
        _devServerConnection = null;

        if (Directory.Exists(_testFolder))
        {
            Directory.Delete(_testFolder, recursive: true);
        }
    }
}
