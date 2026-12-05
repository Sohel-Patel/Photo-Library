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
