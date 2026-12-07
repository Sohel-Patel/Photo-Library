using ImageMagick;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Core.Video;

namespace PhotoLibrary.Core.Tests.Video;

public sealed class VideoPosterGeneratorTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeVideoFrameReader _reader = new();
    private readonly VideoPosterGenerator _generator;
    private readonly ThumbnailPaths _paths;
    private readonly Guid _assetId = Guid.NewGuid();

    public VideoPosterGeneratorTests()
    {
        var layout = new StorageLayout(_folder.Path);
        Directory.CreateDirectory(layout.ThumbsTmp);
        _paths = new ThumbnailPaths(layout);

        var tools = new VideoTools();
        tools.SetFound("pretend-ffmpeg", "ffmpeg version fake");

        _generator = new VideoPosterGenerator(
            _reader, tools, new ThumbnailGenerator(new ThumbnailSettings(SmallPx: 400, PreviewPx: 1920, Quality: 80)), _paths);
    }

    public void Dispose() => _folder.Dispose();

    private string VideoPath => Path.Combine(_folder.Path, "video.mp4");
    private string SmallPath => _paths.GetPath(_assetId, ThumbnailSize.Small);
    private string PreviewPath => _paths.GetPath(_assetId, ThumbnailSize.Preview);

    private Task<ThumbnailResult> MakePosterAsync()
    {
        File.WriteAllBytes(VideoPath, [1, 2, 3, 4]); // the fake never reads it; the file only has to exist
        return _generator.CreateAsync(_assetId, VideoPath, SmallPath, PreviewPath, CancellationToken.None);
    }

    [Fact]
    public async Task LongVideo_PosterIsTakenAtOneSecond()
    {
        await MakePosterAsync();

        Assert.Equal([1d], _reader.RequestedSeconds); // the first try worked, so there was no second try
    }

    [Fact]
    public async Task NoPictureAtOneSecond_PosterIsTakenFromTheFirstFrame()
    {
        _reader.LastPictureAtSeconds = 0.5; // a short video: it ends before 1 s

        await MakePosterAsync();

        Assert.Equal([1d, 0d], _reader.RequestedSeconds); // 1 s gave nothing, so the first frame was asked for
        Assert.True(File.Exists(SmallPath));
    }

    [Fact]
    public async Task NoPictureAtAll_IsAProblemWithTheVideo()
    {
        _reader.FirstPictureAtSeconds = null;

        await Assert.ThrowsAsync<ThumbnailException>(MakePosterAsync);

        Assert.False(File.Exists(SmallPath));
    }

    [Fact]
    public async Task Poster_MakesBothWebpFiles()
    {
        _reader.FrameWidth = 1920;
        _reader.FrameHeight = 1080;

        var size = await MakePosterAsync();

        Assert.Equal(new ThumbnailResult(1920, 1080), size);
        Assert.Equal((400u, 225u), SizeOf(SmallPath));
        Assert.Equal((1920u, 1080u), SizeOf(PreviewPath));
        Assert.Equal(MagickFormat.WebP, new MagickImageInfo(SmallPath).Format);
        Assert.Equal(MagickFormat.WebP, new MagickImageInfo(PreviewPath).Format);
    }

    [Fact]
    public async Task PortraitFrame_GivesAnUprightSize()
    {
        _reader.FrameWidth = 360;
        _reader.FrameHeight = 640;

        var size = await MakePosterAsync();

        Assert.Equal(new ThumbnailResult(360, 640), size);
    }

    [Fact]
    public async Task TemporaryFrame_IsDeletedAfterwards_AlsoAfterAnError()
    {
        var framePath = _paths.GetFramePath(_assetId);

        await MakePosterAsync();
        Assert.False(File.Exists(framePath)); // after success

        _reader.WriteBrokenPicture = true; // the frame is written, but the image library cannot read it
        await Assert.ThrowsAsync<ThumbnailException>(MakePosterAsync);
        Assert.False(File.Exists(framePath)); // after an error
    }

    [Fact]
    public async Task OriginalVideo_IsNeverChanged()
    {
        var bytes = new byte[] { 9, 8, 7, 6, 5 };
        File.WriteAllBytes(VideoPath, bytes);
        var writtenAt = File.GetLastWriteTimeUtc(VideoPath);

        await _generator.CreateAsync(_assetId, VideoPath, SmallPath, PreviewPath, CancellationToken.None);

        Assert.Equal(bytes, File.ReadAllBytes(VideoPath));
        Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(VideoPath));
    }

    [Fact]
    public async Task MissingVideo_IsAProblemWithTheVideo()
    {
        await Assert.ThrowsAsync<ThumbnailException>(() =>
            _generator.CreateAsync(_assetId, Path.Combine(_folder.Path, "gone.mp4"), SmallPath, PreviewPath, CancellationToken.None));
    }

    private static (uint Width, uint Height) SizeOf(string path)
    {
        var info = new MagickImageInfo(path);
        return (info.Width, info.Height);
    }
}
