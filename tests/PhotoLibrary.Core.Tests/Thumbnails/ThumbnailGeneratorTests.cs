using ImageMagick;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Thumbnails;

namespace PhotoLibrary.Core.Tests.Thumbnails;

public sealed class ThumbnailGeneratorTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly ThumbnailGenerator _generator = new(new ThumbnailSettings(SmallPx: 400, PreviewPx: 1920, Quality: 80));

    public ThumbnailGeneratorTests()
    {
        Directory.CreateDirectory(_folder.Path);
    }

    public void Dispose() => _folder.Dispose();

    private string OriginalPath => Path.Combine(_folder.Path, "original");
    private string SmallPath => Path.Combine(_folder.Path, "thumbs", "small.webp");
    private string PreviewPath => Path.Combine(_folder.Path, "thumbs", "preview.webp");

    private ThumbnailResult CreateFrom(byte[] original)
    {
        File.WriteAllBytes(OriginalPath, original);
        return _generator.Create(OriginalPath, SmallPath, PreviewPath, CancellationToken.None);
    }

    private static (uint Width, uint Height) SizeOf(string path)
    {
        var info = new MagickImageInfo(path);
        return (info.Width, info.Height);
    }

    [Fact]
    public void LargePhoto_SmallThumbnailFitsIn400px()
    {
        CreateFrom(TestImages.Jpeg(3000, 2000));

        Assert.Equal((400u, 267u), SizeOf(SmallPath)); // same shape as the photo: 3:2
    }

    [Fact]
    public void LargePhoto_PreviewFitsIn1920px()
    {
        CreateFrom(TestImages.Jpeg(3000, 2000));

        Assert.Equal((1920u, 1280u), SizeOf(PreviewPath));
    }

    [Fact]
    public void TinyPhoto_IsNotMadeBigger()
    {
        CreateFrom(TestImages.Jpeg(300, 200));

        Assert.Equal((300u, 200u), SizeOf(SmallPath));
        Assert.Equal((300u, 200u), SizeOf(PreviewPath));
    }

    [Fact]
    public void Thumbnails_AreWebP()
    {
        CreateFrom(TestImages.Jpeg(800, 600));

        // Checked from the bytes, the same way uploads are checked.
        Assert.Equal("image/webp", MediaTypeDetector.Detect(File.ReadAllBytes(SmallPath))?.MimeType);
        Assert.Equal("image/webp", MediaTypeDetector.Detect(File.ReadAllBytes(PreviewPath))?.MimeType);
    }

    [Fact]
    public void SidewaysPhoto_ThumbnailIsUpright()
    {
        // Saved as 800 x 600, red on the left, with "rotate 90° clockwise" (like a phone held upright).
        CreateFrom(TestImages.Jpeg(800, 600, Orientation.RightTop));

        Assert.Equal((300u, 400u), SizeOf(SmallPath)); // now taller than wide

        // Turned 90° clockwise, the red left side is now at the top.
        using var small = new MagickImage(SmallPath);
        var pixels = small.GetPixels();
        var top = pixels.GetPixel(150, 20).ToColor()!;
        var bottom = pixels.GetPixel(150, 380).ToColor()!;
        Assert.True(top.R > top.B, "The top should be red");
        Assert.True(bottom.B > bottom.R, "The bottom should be blue");
    }

    [Fact]
    public void SidewaysPhoto_ReportsUprightWidthAndHeight()
    {
        var result = CreateFrom(TestImages.Jpeg(800, 600, Orientation.RightTop));

        Assert.Equal(new ThumbnailResult(600, 800), result);
    }

    [Fact]
    public void NormalPhoto_ReportsItsWidthAndHeight()
    {
        var result = CreateFrom(TestImages.Jpeg(3000, 2000));

        Assert.Equal(new ThumbnailResult(3000, 2000), result);
    }

    [Fact]
    public async Task OriginalFile_IsNotChanged()
    {
        File.WriteAllBytes(OriginalPath, TestImages.Jpeg(3000, 2000, Orientation.RightTop));
        var hashBefore = await Sha256Hash.ComputeAsync(OriginalPath, CancellationToken.None);
        var changedBefore = File.GetLastWriteTimeUtc(OriginalPath);

        _generator.Create(OriginalPath, SmallPath, PreviewPath, CancellationToken.None);

        Assert.Equal(hashBefore, await Sha256Hash.ComputeAsync(OriginalPath, CancellationToken.None));
        Assert.Equal(changedBefore, File.GetLastWriteTimeUtc(OriginalPath));
    }

    [Fact]
    public void BrokenFile_GivesAClearError()
    {
        // Starts like a JPEG, but has no picture inside.
        File.WriteAllBytes(OriginalPath, TestFiles.Jpeg());

        var error = Assert.Throws<ThumbnailException>(
            () => _generator.Create(OriginalPath, SmallPath, PreviewPath, CancellationToken.None));

        Assert.Contains("cannot be made into thumbnails", error.Message);
        Assert.False(File.Exists(SmallPath));
        Assert.False(File.Exists(PreviewPath));
    }

    [Fact]
    public void MissingFile_GivesAClearError()
    {
        var error = Assert.Throws<ThumbnailException>(
            () => _generator.Create(OriginalPath, SmallPath, PreviewPath, CancellationToken.None));

        Assert.Contains("does not exist", error.Message);
    }

    [Fact]
    public void HeifPhoto_GetsThumbnails()
    {
        var heif = TestImages.Heif(800, 600);
        Assert.Equal("image/heif", MediaTypeDetector.Detect(heif)?.MimeType); // the server would accept it

        var result = CreateFrom(heif);

        Assert.Equal(new ThumbnailResult(800, 600), result);
        Assert.Equal((400u, 300u), SizeOf(SmallPath));
    }

    [Fact]
    public void HeicFormat_CanBeRead()
    {
        // We cannot make a real HEIC file in a test (see TestImages.Heif), so at least check that
        // the image library we ship can read HEIC.
        var heic = MagickNET.SupportedFormats.Single(f => f.Format == MagickFormat.Heic);

        Assert.True(heic.SupportsReading);
    }

    [Fact]
    public void HugePhoto_IsReadAtSmallerSize()
    {
        // 200 MP. Read at full size this needs about 600 MB of memory.
        File.WriteAllBytes(OriginalPath, TestImages.HugeGreyJpeg(16384, 12288));

        using var image = ThumbnailGenerator.Read(OriginalPath, previewPx: 1920);

        Assert.Equal(16384u, image.BaseWidth); // the size in the file
        Assert.True(image.Width < 16384 / 2, $"Read at {image.Width} px wide; expected much less than 16384");
        Assert.True(image.Height >= 1920, "Still big enough for a sharp preview");
    }

    [Theory]
    [InlineData(4000, 3000)] // a normal 12 MP phone photo: smaller than the read size on one side
    [InlineData(300, 200)]   // a tiny photo
    public void NormalPhoto_IsNeverReadBiggerThanItIs(int width, int height)
    {
        File.WriteAllBytes(OriginalPath, TestImages.Jpeg(width, height));

        using var image = ThumbnailGenerator.Read(OriginalPath, previewPx: 1920);

        Assert.True(image.Width <= width, $"Read at {image.Width} px wide, but the photo is only {width} px wide");
        Assert.True(image.Height <= height, $"Read at {image.Height} px high, but the photo is only {height} px high");
    }

    [Fact]
    public void HugePhoto_GetsThumbnailsAndReportsFullSize()
    {
        var result = CreateFrom(TestImages.HugeGreyJpeg(16384, 12288));

        Assert.Equal(new ThumbnailResult(16384, 12288), result);
        Assert.Equal((1920u, 1440u), SizeOf(PreviewPath));
        Assert.Equal((400u, 300u), SizeOf(SmallPath));
    }

    [Fact]
    public void Finished_LeavesNoTempFiles()
    {
        CreateFrom(TestImages.Jpeg(800, 600));

        var files = Directory.GetFiles(Path.GetDirectoryName(SmallPath)!).Select(Path.GetFileName).Order();
        Assert.Equal(["preview.webp", "small.webp"], files);
    }

    [Fact]
    public void CancelledBeforeStart_WritesNothing()
    {
        File.WriteAllBytes(OriginalPath, TestImages.Jpeg(800, 600));

        Assert.Throws<OperationCanceledException>(
            () => _generator.Create(OriginalPath, SmallPath, PreviewPath, new CancellationToken(canceled: true)));

        Assert.False(File.Exists(SmallPath));
        Assert.False(File.Exists(PreviewPath));
    }

    [Fact]
    public void MemoryLimitAndTempFolder_AreApplied()
    {
        // These settings count for the whole program, so put back the old limit at the end.
        var limitBefore = ImageEngine.MemoryLimitBytes;
        var tempFolder = Path.Combine(_folder.Path, "magick-tmp");
        Directory.CreateDirectory(tempFolder);

        try
        {
            ImageEngine.Configure(memoryLimitMb: 256, tempFolder);

            Assert.Equal(256UL * 1024 * 1024, ImageEngine.MemoryLimitBytes);
        }
        finally
        {
            ImageEngine.Configure((int)(limitBefore / 1024 / 1024), Path.GetTempPath());
        }
    }
}
