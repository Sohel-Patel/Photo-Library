using PhotoLibrary.Core.Storage;
using PhotoLibrary.Core.Thumbnails;

namespace PhotoLibrary.Core.Tests.Thumbnails;

public class ThumbnailPathsTests
{
    private static readonly StorageLayout Layout = new(Path.Combine(Path.GetTempPath(), "PhotoRoot"));
    private static readonly ThumbnailPaths Paths = new(Layout);
    private static readonly Guid AssetId = Guid.Parse("ab12cd34-0000-0000-0000-000000000001");

    [Fact]
    public void ThumbnailPath_IsInsideThumbsFolder()
    {
        var path = Paths.GetPath(AssetId, ThumbnailSize.Small);

        Assert.StartsWith(Layout.Thumbs + Path.DirectorySeparatorChar, path);
    }

    [Fact]
    public void ThumbnailPath_UsesAssetIdNotFileName()
    {
        Assert.Equal(
            Path.Combine(Layout.Thumbs, "ab", "ab12cd34-0000-0000-0000-000000000001-small.webp"),
            Paths.GetPath(AssetId, ThumbnailSize.Small));

        Assert.Equal(
            Path.Combine(Layout.Thumbs, "ab", "ab12cd34-0000-0000-0000-000000000001-preview.webp"),
            Paths.GetPath(AssetId, ThumbnailSize.Preview));
    }

    [Fact]
    public void BothThumbnails_AreInTheSameFolder()
    {
        var small = Paths.GetPath(AssetId, ThumbnailSize.Small);
        var preview = Paths.GetPath(AssetId, ThumbnailSize.Preview);

        Assert.Equal(Paths.GetFolder(AssetId), Path.GetDirectoryName(small));
        Assert.Equal(Paths.GetFolder(AssetId), Path.GetDirectoryName(preview));
    }
}
