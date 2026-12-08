using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.UI.Viewer;

namespace PhotoLibrary.UI.Tests.Viewer;

/// <summary>
/// Task 3.3f-2: which picture a zoomed photo may use. The 1,920 px preview is enough until the person zooms in; then the page loads
/// the original ("the sharper picture"). Only some photos may do that: the browser must be able to draw the file, and it must not be
/// so big that the phone runs out of memory. Everything else stays on the preview.
/// </summary>
public sealed class ViewerZoomSourceTests
{
    private const string OriginalLink = "/api/v1/files/0123456789abcdef0123456789abcdef/original?u=1&v=2&exp=3&sig=4";

    private static AssetSummary Asset(
        string type = "Photo",
        string mimeType = "image/jpeg",
        int? width = 4000,
        int? height = 3000,
        string thumbStatus = "Ready",
        string original = OriginalLink) =>
        new(
            Guid.NewGuid(),
            type,
            mimeType,
            "IMG_0001.JPG",
            3_000_000,
            width,
            height,
            null,
            new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Unspecified),
            thumbStatus,
            false,
            new AssetUrls(
                thumbStatus == "Ready" ? "/api/v1/files/s/small?x=1" : null,
                thumbStatus == "Ready" ? "/api/v1/files/p/preview?x=1" : null,
                original));

    private static ViewerSlide Shown(AssetSummary asset) => new(0, asset);

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/png")]
    [InlineData("image/webp")]
    [InlineData("image/gif")]
    public void JpegPngWebpGif_CanUseTheOriginalWhenZoomed(string mimeType)
    {
        var slide = Shown(Asset(mimeType: mimeType));

        Assert.Equal(OriginalLink, slide.SharpUrl);
    }

    [Theory]
    [InlineData("image/heic")]
    [InlineData("image/heif")]
    public void HeicPhoto_StaysOnThePreviewWhenZoomed(string mimeType)
    {
        // Chrome and the Android WebView cannot draw HEIC / HEIF, so the original would be a broken picture.
        var slide = Shown(Asset(mimeType: mimeType));

        Assert.Null(slide.SharpUrl);
        Assert.Equal(ViewerKind.Photo, slide.Kind); // it still shows its preview
    }

    [Fact]
    public void PhotoOf25MegapixelsOrLess_CanUseTheOriginal_ButAnyBiggerOneCannot()
    {
        var exactly25 = Shown(Asset(width: 5000, height: 5000));
        var justOver = Shown(Asset(width: 5001, height: 5000));
        var fiftyMegapixels = Shown(Asset(width: 8160, height: 6120));

        Assert.NotNull(exactly25.SharpUrl);
        Assert.Null(justOver.SharpUrl);
        Assert.Null(fiftyMegapixels.SharpUrl);
    }

    [Fact]
    public void PhotoWhoseSizeIsNotKnown_StaysOnThePreview()
    {
        // Without the size nobody can tell if the original is too big for the phone.
        Assert.Null(Shown(Asset(width: null, height: null)).SharpUrl);
        Assert.Null(Shown(Asset(width: 4000, height: null)).SharpUrl);
    }

    [Fact]
    public void DroppedOriginalLink_StaysOnThePreview()
    {
        // FileLinks makes the link empty when the server sent one that must not be used.
        Assert.Null(Shown(Asset(original: "")).SharpUrl);
    }

    [Fact]
    public void Video_CannotZoom()
    {
        var video = Shown(Asset(type: "Video", mimeType: "video/mp4"));

        Assert.Equal(ViewerKind.Video, video.Kind);
        Assert.Null(video.SharpUrl);
    }

    [Fact]
    public void PhotoWithoutPreview_CannotZoom()
    {
        var pending = Shown(Asset(thumbStatus: "Pending"));

        Assert.Equal(ViewerKind.PhotoWithoutPreview, pending.Kind);
        Assert.Null(pending.SharpUrl);
    }

    [Fact]
    public void Neighbours_GetNoSharpLink()
    {
        var asset = Asset();

        Assert.Null(new ViewerSlide(-1, asset).SharpUrl);
        Assert.Null(new ViewerSlide(1, asset).SharpUrl);
        Assert.NotNull(new ViewerSlide(0, asset).SharpUrl);
    }
}
