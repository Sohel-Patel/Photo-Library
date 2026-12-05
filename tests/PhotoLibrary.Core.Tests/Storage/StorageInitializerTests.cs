using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

public sealed class StorageInitializerTests : IDisposable
{
    private readonly TempFolder _root = new();

    public void Dispose() => _root.Dispose();

    [Fact]
    public async Task Creates_all_folders()
    {
        var layout = new StorageLayout(_root.Path);

        await StorageInitializer.EnsureCreatedAsync(layout, CancellationToken.None);

        Assert.All(layout.RequiredFolders, folder => Assert.True(Directory.Exists(folder), $"Missing: {folder}"));
    }

    [Fact]
    public async Task Running_twice_is_safe_and_keeps_existing_files()
    {
        var layout = new StorageLayout(_root.Path);
        await StorageInitializer.EnsureCreatedAsync(layout, CancellationToken.None);
        var existingFile = Path.Combine(layout.Library, "photo.jpg");
        await File.WriteAllTextAsync(existingFile, "not really a photo");

        await StorageInitializer.EnsureCreatedAsync(layout, CancellationToken.None);

        Assert.True(File.Exists(existingFile));
    }

    [Fact]
    public async Task Leaves_no_write_test_file_behind()
    {
        var layout = new StorageLayout(_root.Path);

        await StorageInitializer.EnsureCreatedAsync(layout, CancellationToken.None);

        Assert.Empty(Directory.GetFiles(layout.Data));
    }

    [Fact]
    public async Task Gives_a_clear_error_when_the_root_is_a_file()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_root.Path)!);
        await File.WriteAllTextAsync(_root.Path, "I am a file, not a folder");
        var layout = new StorageLayout(_root.Path);

        var error = await Assert.ThrowsAsync<StorageInitializationException>(
            () => StorageInitializer.EnsureCreatedAsync(layout, CancellationToken.None));

        Assert.Contains("Cannot create the folder", error.Message);
        Assert.Contains(_root.Path, error.Message);
    }

    [Fact]
    public async Task Stops_when_cancelled()
    {
        var layout = new StorageLayout(_root.Path);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => StorageInitializer.EnsureCreatedAsync(layout, cts.Token));
    }
}
