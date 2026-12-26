using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Core.Tests.Storage;

public class StorageLayoutTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "PhotoRoot");

    [Fact]
    public void Builds_every_folder_under_the_root()
    {
        var layout = new StorageLayout(Root);

        Assert.Equal(Path.Combine(Root, "library"), layout.Library);
        Assert.Equal(Path.Combine(Root, "thumbs"), layout.Thumbs);
        Assert.Equal(Path.Combine(Root, "thumbs", "tmp"), layout.ThumbsTmp);
        Assert.Equal(Path.Combine(Root, "uploads", "tmp"), layout.UploadsTmp);
        Assert.Equal(Path.Combine(Root, "data"), layout.Data);
        Assert.Equal(Path.Combine(Root, "data", "library.db"), layout.DatabaseFile);
        Assert.Equal(Path.Combine(Root, "data", "jwt-signing.key"), layout.SigningKeyFile);
        Assert.Equal(Path.Combine(Root, "data", "server-identity.key"), layout.ServerKeyFile);
        Assert.Equal(Path.Combine(Root, "backups", "db"), layout.BackupsDb);
        Assert.Equal(Path.Combine(Root, "logs"), layout.Logs);
    }

    [Fact]
    public void Required_folders_are_all_inside_the_root()
    {
        var layout = new StorageLayout(Root);

        Assert.Equal(7, layout.RequiredFolders.Count);
        Assert.All(layout.RequiredFolders, folder => Assert.StartsWith(layout.Root, folder));
    }

    [Fact]
    public void SavedPath_BecomesFullPathInsideRoot()
    {
        var layout = new StorageLayout(Root);

        var fullPath = layout.ToFullPath("library/suhel/2026/12/IMG_0001.jpg");

        Assert.Equal(Path.Combine(Root, "library", "suhel", "2026", "12", "IMG_0001.jpg"), fullPath);
    }

    [Theory]
    [InlineData("../outside.jpg")]
    [InlineData("library/../../outside.jpg")]
    [InlineData("")]
    public void SavedPathLeavingRoot_IsRefused(string relativePath)
    {
        var layout = new StorageLayout(Root);

        Assert.Throws<ArgumentException>(() => layout.ToFullPath(relativePath));
    }

    [Fact]
    public void AbsoluteSavedPath_IsRefused()
    {
        var layout = new StorageLayout(Root);
        var elsewhere = Path.Combine(Path.GetTempPath(), "SomewhereElse", "secret.txt");

        Assert.Throws<ArgumentException>(() => layout.ToFullPath(elsewhere));
    }

    [Fact]
    public void Full_path_becomes_saved_path_with_forward_slashes()
    {
        var layout = new StorageLayout(Root);

        var relativePath = layout.ToRelativePath(Path.Combine(Root, "library", "suhel", "2026", "12", "IMG_0001.jpg"));

        Assert.Equal("library/suhel/2026/12/IMG_0001.jpg", relativePath);
    }

    [Fact]
    public void Full_path_outside_root_cannot_become_saved_path()
    {
        var layout = new StorageLayout(Root);
        var elsewhere = Path.Combine(Path.GetTempPath(), "SomewhereElse", "secret.txt");

        Assert.Throws<ArgumentException>(() => layout.ToRelativePath(elsewhere));
        Assert.Throws<ArgumentException>(() => layout.ToRelativePath(Root));
    }

    [Fact]
    public void Can_be_built_from_options()
    {
        var layout = StorageLayout.FromOptions(new PhotoLibraryOptions { StorageRoot = Root });

        Assert.Equal(Root, layout.Root);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/folder")]
    public void Rejects_a_root_that_is_not_absolute(string storageRoot)
    {
        Assert.Throws<ArgumentException>(() => new StorageLayout(storageRoot));
    }
}
