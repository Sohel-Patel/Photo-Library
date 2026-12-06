using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// The temp copy of the dev library for check 2.4's Release server. Each test uses its own made-up "library" and its
/// own parent folder in %TEMP% (never the real .devdata, never the real temp folder of the checks).
/// </summary>
public sealed class StorageCopyTests : IDisposable
{
    private readonly string _testFolder = Path.Combine(Path.GetTempPath(), "pl-storagecopy-tests-" + Guid.NewGuid().ToString("N"));

    private string Source => Path.Combine(_testFolder, "source");

    // Named like the real one, so StorageCopy agrees to delete folders in it.
    private string Parent => Path.Combine(_testFolder, StorageCopy.ParentFolderName);

    public StorageCopyTests()
    {
        Write("data/library.db", "database");
        Write("data/library.db-wal", "newest rows");
        Write("data/library.db-shm", "index");
        Write("data/jwt-signing.key", "key");
        Write("library/suhel/2026/12/IMG_1.jpg", "photo");
        Directory.CreateDirectory(Path.Combine(Source, "uploads", "tmp")); // an empty folder
    }

    [Fact]
    public async Task StorageCopy_CopiesTheDatabaseWithItsWalFiles()
    {
        // Like a running dev server: the database is open for writing while it is copied.
        await using (new FileStream(Path.Combine(Source, "data", "library.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            var copy = await StorageCopy.CreateAsync(Source, Parent, CancellationToken.None);

            Assert.Equal("database", Read(copy.StorageRoot, "data/library.db"));
            Assert.Equal("newest rows", Read(copy.StorageRoot, "data/library.db-wal"));
            Assert.Equal("index", Read(copy.StorageRoot, "data/library.db-shm"));
            Assert.Equal("photo", Read(copy.StorageRoot, "library/suhel/2026/12/IMG_1.jpg"));
            Assert.True(Directory.Exists(Path.Combine(copy.StorageRoot, "uploads", "tmp")));
            Assert.Equal(5, copy.Files);
        }
    }

    [Fact]
    public async Task StorageCopy_ChangesNothingInTheOriginal()
    {
        var before = Describe(Source);

        var copy = await StorageCopy.CreateAsync(Source, Parent, CancellationToken.None);
        copy.Delete();

        Assert.Equal(before, Describe(Source));
    }

    [Fact]
    public async Task StorageCopy_DeleteRemovesTheWholeFolder()
    {
        var copy = await StorageCopy.CreateAsync(Source, Parent, CancellationToken.None);
        Directory.CreateDirectory(copy.PublishFolder);
        File.WriteAllText(Path.Combine(copy.PublishFolder, "PhotoLibrary.Server.dll"), "build");

        Assert.True(copy.Delete());

        Assert.False(Directory.Exists(copy.Folder));
        Assert.True(File.Exists(Path.Combine(Source, "data", "library.db"))); // the original is still there
    }

    [Fact]
    public async Task LeftoverCopies_AreFoundByTheirFolderName()
    {
        var leftover = await StorageCopy.CreateAsync(Source, Parent, CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(Parent, "2.3-" + Guid.NewGuid().ToString("N"))); // another check's folder
        Directory.CreateDirectory(Path.Combine(Parent, "2.4-not-ours"));                       // a name we never make

        Assert.Equal([leftover.Folder], StorageCopy.FindLeftovers(Parent));
        Assert.Equal(1, StorageCopy.DeleteLeftovers(Parent));
        Assert.False(Directory.Exists(leftover.Folder));
        Assert.True(Directory.Exists(Path.Combine(Parent, "2.4-not-ours")));
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(Source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Read(string root, string relative) => File.ReadAllText(Path.Combine(root, relative));

    private static string Describe(string folder) => string.Join("\n",
        Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => File.Exists(path)
                ? $"{path}|{File.ReadAllText(path)}|{File.GetLastWriteTimeUtc(path).Ticks}"
                : path));

    public void Dispose()
    {
        if (Directory.Exists(_testFolder))
        {
            Directory.Delete(_testFolder, recursive: true);
        }
    }
}
