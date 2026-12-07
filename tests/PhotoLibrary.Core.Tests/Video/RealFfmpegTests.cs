using ImageMagick;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Core.Video;

namespace PhotoLibrary.Core.Tests.Video;

/// <summary>
/// These tests start the REAL ffmpeg program and make test clips with it.
/// When FFmpeg is not installed, every test here is skipped.
/// </summary>
public sealed class RealFfmpegTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FfmpegFrameReader _reader = new(TimeSpan.FromSeconds(30));

    public RealFfmpegTests()
    {
        Directory.CreateDirectory(_folder.Path);
    }

    public void Dispose() => _folder.Dispose();

    private string ClipPath => Path.Combine(_folder.Path, "clip.mp4");
    private string FramePath => Path.Combine(_folder.Path, "frame.png");

    private static string Ffmpeg => RealFfmpeg.Path!;

    [FfmpegFact]
    public async Task RealFfmpeg_ReadsItsVersion()
    {
        var version = await _reader.ReadVersionAsync(Ffmpeg, CancellationToken.None);

        Assert.StartsWith("ffmpeg version", version);
        Assert.DoesNotContain("Copyright", version);
    }

    [FfmpegFact]
    public async Task RealFfmpeg_MakesAFrameOfAClip()
    {
        RealFfmpeg.MakeClip(ClipPath, seconds: 3);

        var made = await _reader.TryReadFrameAsync(Ffmpeg, ClipPath, 1, FramePath, CancellationToken.None);

        Assert.True(made);
        var info = new MagickImageInfo(FramePath);
        Assert.Equal((640u, 360u), (info.Width, info.Height));
    }

    [FfmpegFact]
    public async Task RealFfmpeg_PortraitVideoIsUpright()
    {
        // Saved as 640 x 360 with "turn 90 degrees": people see it as 360 wide and 640 high.
        RealFfmpeg.MakeClip(ClipPath, seconds: 3, width: 640, height: 360, turnedBy90: true);

        await _reader.TryReadFrameAsync(Ffmpeg, ClipPath, 1, FramePath, CancellationToken.None);

        var info = new MagickImageInfo(FramePath);
        Assert.Equal((360u, 640u), (info.Width, info.Height));
    }

    [FfmpegFact]
    public async Task RealFfmpeg_ShortClipHasNoPictureAtOneSecond_ButHasAPoster()
    {
        RealFfmpeg.MakeClip(ClipPath, seconds: 0.5);
        Assert.False(await _reader.TryReadFrameAsync(Ffmpeg, ClipPath, 1, FramePath, CancellationToken.None));
        Assert.False(File.Exists(FramePath));

        // The poster generator then asks for the first picture.
        var layout = new StorageLayout(Path.Combine(_folder.Path, "storage"));
        Directory.CreateDirectory(layout.ThumbsTmp);
        var tools = new VideoTools();
        tools.SetFound(Ffmpeg, "ffmpeg version real");
        var generator = new VideoPosterGenerator(
            _reader, tools, new ThumbnailGenerator(new ThumbnailSettings(400, 1920, 80)), new ThumbnailPaths(layout));
        var small = Path.Combine(_folder.Path, "small.webp");
        var preview = Path.Combine(_folder.Path, "preview.webp");

        var size = await generator.CreateAsync(Guid.NewGuid(), ClipPath, small, preview, CancellationToken.None);

        Assert.Equal(new ThumbnailResult(640, 360), size);
        Assert.True(File.Exists(small));
        Assert.True(File.Exists(preview));
    }

    [FfmpegFact]
    public async Task RealFfmpeg_BrokenVideo_IsAProblemWithTheVideo()
    {
        RealFfmpeg.MakeClip(ClipPath, seconds: 3);
        var bytes = await File.ReadAllBytesAsync(ClipPath);
        await File.WriteAllBytesAsync(ClipPath, bytes.AsSpan(0, bytes.Length / 2).ToArray()); // cut in half

        var problem = await Assert.ThrowsAsync<ThumbnailException>(() =>
            _reader.TryReadFrameAsync(Ffmpeg, ClipPath, 1, FramePath, CancellationToken.None));

        Assert.Contains("clip.mp4", problem.Message);
        Assert.False(File.Exists(FramePath));
    }

    [FfmpegFact]
    public async Task RealFfmpeg_TimeLimit_StopsIt()
    {
        RealFfmpeg.MakeClip(ClipPath, seconds: 3);
        var impatient = new FfmpegFrameReader(TimeSpan.FromMilliseconds(1)); // ffmpeg cannot even start in this time

        var problem = await Assert.ThrowsAsync<ThumbnailException>(() =>
            impatient.TryReadFrameAsync(Ffmpeg, ClipPath, 1, FramePath, CancellationToken.None));

        Assert.Contains("needed more than", problem.Message);
    }

    [FfmpegFact]
    public async Task RealFfmpeg_ServerStopping_IsNotATimeLimitProblem()
    {
        RealFfmpeg.MakeClip(ClipPath, seconds: 3);
        using var stopping = new CancellationTokenSource();
        await stopping.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _reader.TryReadFrameAsync(Ffmpeg, ClipPath, 1, FramePath, stopping.Token));
    }
}
