using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ImageMagick;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Core.Tests.Video;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Core.Video;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Thumbnails;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Thumbnails;

/// <summary>
/// Video posters (task 2.7b). FFmpeg is pretend here (<see cref="FakeVideoFrameReader"/>): these tests
/// work on every computer, with or without FFmpeg installed. The real FFmpeg is in the Core tests.
/// </summary>
public sealed class VideoPosterTests
{
    private static byte[] VideoBytes() => TestFiles.Mp4(DateTime.UtcNow);

    // ----- Without FFmpeg -----

    [Fact]
    public async Task WithoutFfmpeg_VideosStayPendingAndTheJobEnds()
    {
        await using var server = await StartAsync(); // a new test server has no FFmpeg
        var video = await AddAssetAsync(server, VideoBytes(), AssetType.Video);
        var photo = await AddAssetAsync(server, TestImages.Jpeg(800, 600));

        var result = await RunUntilDoneAsync(server); // it returns: the job does not loop

        Assert.Equal(new ThumbnailBatchResult(Ready: 1, Failed: 0, TryAgainLater: 0), result);
        Assert.Equal(ThumbStatus.Pending, (await GetAssetAsync(server, video)).ThumbStatus);
        Assert.Null((await GetAssetAsync(server, video)).ThumbError); // not an error: FFmpeg is optional
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, photo)).ThumbStatus);
    }

    // ----- With FFmpeg -----

    [Fact]
    public async Task WithFfmpeg_VideoGetsBothFilesReadyAndANewVersion()
    {
        await using var server = await StartAsync();
        FfmpegWasFound(server);
        var video = await AddAssetAsync(server, VideoBytes(), AssetType.Video);

        var result = await RunBatchAsync(server);

        Assert.Equal(new ThumbnailBatchResult(Ready: 1, Failed: 0, TryAgainLater: 0), result);
        var asset = await GetAssetAsync(server, video);
        Assert.Equal(ThumbStatus.Ready, asset.ThumbStatus);
        Assert.Equal(1, asset.ThumbVersion); // new files: the links change
        Assert.Equal("image/webp", MediaTypeDetector.Detect(await File.ReadAllBytesAsync(ThumbnailPath(server, video, ThumbnailSize.Small)))?.MimeType);
        Assert.Equal("image/webp", MediaTypeDetector.Detect(await File.ReadAllBytesAsync(ThumbnailPath(server, video, ThumbnailSize.Preview)))?.MimeType);
    }

    [Fact]
    public async Task WithFfmpeg_VideoGetsItsUprightWidthAndHeight()
    {
        await using var server = await StartAsync();
        FfmpegWasFound(server).FrameWidth = 360; // a portrait video: FFmpeg gives the picture upright
        FfmpegWasFound(server).FrameHeight = 640;
        var video = await AddAssetAsync(server, VideoBytes(), AssetType.Video);

        await RunBatchAsync(server);

        var asset = await GetAssetAsync(server, video);
        Assert.Equal(360, asset.Width);
        Assert.Equal(640, asset.Height);
        Assert.Null(asset.DurationSeconds); // the length is not part of this task
    }

    [Fact]
    public async Task WithFfmpeg_VideoOriginalIsNotChanged()
    {
        await using var server = await StartAsync();
        FfmpegWasFound(server);
        var bytes = VideoBytes();
        var video = await AddAssetAsync(server, bytes, AssetType.Video);

        await RunBatchAsync(server);

        var asset = await GetAssetAsync(server, video);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(server.StorageRoot, asset.RelativePath)));
    }

    [Fact]
    public async Task BrokenVideo_BecomesFailedWithAReason_AndTheJobGoesOn()
    {
        await using var server = await StartAsync();
        var ffmpeg = FfmpegWasFound(server);
        var broken = await AddAssetAsync(server, VideoBytes(), AssetType.Video);
        var good = await AddAssetAsync(server, VideoBytes(), AssetType.Video);
        var photo = await AddAssetAsync(server, TestImages.Jpeg(800, 600));
        ffmpeg.ProblemWith = path =>
            path.Contains(broken.ToString()) ? new ThumbnailException("FFmpeg cannot read 'x.mp4' (exit code 183): Invalid data found") : null;

        var result = await RunBatchAsync(server);

        Assert.Equal(new ThumbnailBatchResult(Ready: 2, Failed: 1, TryAgainLater: 0), result);
        var failed = await GetAssetAsync(server, broken);
        Assert.Equal(ThumbStatus.Failed, failed.ThumbStatus);
        Assert.Contains("Invalid data found", failed.ThumbError);
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, good)).ThumbStatus);
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, photo)).ThumbStatus);
    }

    [Fact]
    public async Task VideoWithNoPictureAtAll_BecomesFailed()
    {
        await using var server = await StartAsync();
        FfmpegWasFound(server).FirstPictureAtSeconds = null;
        var video = await AddAssetAsync(server, VideoBytes(), AssetType.Video);

        await RunBatchAsync(server);

        Assert.Equal(ThumbStatus.Failed, (await GetAssetAsync(server, video)).ThumbStatus);
    }

    [Fact]
    public async Task FfmpegCannotStart_VideoStaysPendingForLater()
    {
        await using var server = await StartAsync();
        var ffmpeg = FfmpegWasFound(server);
        var video = await AddAssetAsync(server, VideoBytes(), AssetType.Video);
        ffmpeg.ProblemWith = _ => new InvalidOperationException("'ffmpeg' cannot be started: access denied"); // not the video's fault

        var first = await RunBatchAsync(server);

        Assert.Equal(1, first.TryAgainLater);
        var waiting = await GetAssetAsync(server, video);
        Assert.Equal(ThumbStatus.Pending, waiting.ThumbStatus);
        Assert.Null(waiting.ThumbError);
        Assert.Equal(0, waiting.ThumbVersion);

        ffmpeg.ProblemWith = _ => null; // the problem goes away
        Assert.Equal(1, (await RunBatchAsync(server)).Ready);
    }

    [Fact]
    public async Task VideoInTheTrash_IsSkipped_AndGetsItsPosterAfterRestore()
    {
        await using var server = await StartAsync();
        FfmpegWasFound(server);
        var video = await AddAssetAsync(server, VideoBytes(), AssetType.Video, deletedAtUtc: DateTime.UtcNow);

        var inTrash = await RunBatchAsync(server);

        Assert.Equal(0, inTrash.Total); // not even looked at
        Assert.Equal(ThumbStatus.Pending, (await GetAssetAsync(server, video)).ThumbStatus);

        await server.WithDatabaseAsync(async (db, _) =>
        {
            (await db.Assets.FindAsync(video))!.DeletedAtUtc = null; // restored
            return await db.SaveChangesAsync();
        });

        Assert.Equal(1, (await RunBatchAsync(server)).Ready);
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, video)).ThumbStatus);
    }

    [Fact]
    public async Task TemporaryPictures_AreNotLeftInTheTmpFolder()
    {
        await using var server = await StartAsync();
        var ffmpeg = FfmpegWasFound(server);
        await AddAssetAsync(server, VideoBytes(), AssetType.Video);
        var broken = await AddAssetAsync(server, VideoBytes(), AssetType.Video);
        ffmpeg.WriteBrokenPicture = true; // the picture is written, but it cannot be read

        await RunBatchAsync(server);

        Assert.Equal(ThumbStatus.Failed, (await GetAssetAsync(server, broken)).ThumbStatus);
        var layout = server.Factory.Services.GetRequiredService<PhotoLibrary.Core.Storage.StorageLayout>();
        Assert.Empty(Directory.GetFiles(layout.ThumbsTmp));
    }

    // ----- Videos that waited for FFmpeg -----

    [Fact]
    public async Task VideoThatWaitedWithoutFfmpeg_GetsItsPosterAfterARestartThatFindsIt()
    {
        using var folder = new TempFolder();
        var storage = Path.Combine(folder.Path, "storage");
        var ffmpegFile = Path.Combine(folder.Path, FfmpegLocator.ExecutableName);
        var bytes = VideoBytes();

        // First start: no FFmpeg. The video waits.
        Guid video;
        await using (var first = new ApiTestServer(storage))
        {
            Assert.Equal(HttpStatusCode.Created, (await first.SetupAsync()).StatusCode);
            video = await AddAssetAsync(first, bytes, AssetType.Video);
            await RunUntilDoneAsync(first);
            Assert.Equal(ThumbStatus.Pending, (await GetAssetAsync(first, video)).ThumbStatus);
        }

        // Second start on the same data, now with FFmpeg: the job of the start itself does the video. Nobody asks for it.
        await File.WriteAllTextAsync(ffmpegFile, "pretend ffmpeg");
        await using var second = new ApiTestServer(
            storage,
            new Dictionary<string, string?> { [nameof(PhotoLibraryOptions.FfmpegPath)] = ffmpegFile },
            thumbnailJob: true);
        await WaitUntilAsync(async () => (await GetAssetAsync(second, video)).ThumbStatus == ThumbStatus.Ready, "the waiting video is Ready");

        var asset = await GetAssetAsync(second, video);
        Assert.Null(asset.ThumbError);
        Assert.True(File.Exists(ThumbnailPath(second, video, ThumbnailSize.Small)));
        Assert.True(File.Exists(ThumbnailPath(second, video, ThumbnailSize.Preview)));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(storage, asset.RelativePath)));
    }

    // ----- Links and files -----

    [Fact]
    public async Task VideoWithPoster_HasSmallAndPreviewLinksInTheList()
    {
        await using var server = await StartAsync();
        FfmpegWasFound(server);
        var video = await AddAssetAsync(server, VideoBytes(), AssetType.Video);
        await RunBatchAsync(server);
        var pending = await AddAssetAsync(server, VideoBytes(), AssetType.Video); // added after: still waiting

        var items = await ListThisMonthAsync(server);

        var made = items.Single(i => i.Id == video);
        Assert.StartsWith($"/api/v1/files/{video:N}/small?", made.Urls.Small);
        Assert.StartsWith($"/api/v1/files/{video:N}/preview?", made.Urls.Preview);
        var waiting = items.Single(i => i.Id == pending);
        Assert.Null(waiting.Urls.Small); // no poster yet: no links
        Assert.Null(waiting.Urls.Preview);
    }

    [Fact]
    public async Task VideoPosterLink_ServesAWebpFile()
    {
        await using var server = await StartAsync();
        FfmpegWasFound(server);
        var video = await AddAssetAsync(server, VideoBytes(), AssetType.Video);
        await RunBatchAsync(server);
        var item = (await ListThisMonthAsync(server)).Single(i => i.Id == video);

        var response = await server.Client.GetAsync(item.Urls.Small); // a signed link: no login needed

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/webp", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task DeleteForever_RemovesThePosterFiles()
    {
        await using var server = await StartAsync();
        FfmpegWasFound(server);
        var video = await AddAssetAsync(server, VideoBytes(), AssetType.Video);
        await RunBatchAsync(server);
        var files = new[]
        {
            ThumbnailPath(server, video, ThumbnailSize.Small),
            ThumbnailPath(server, video, ThumbnailSize.Preview),
        };
        Assert.All(files, f => Assert.True(File.Exists(f)));
        var token = (await server.LoginOkAsync()).AccessToken;

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{video}", token)).StatusCode); // to the trash
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{video}", token)).StatusCode);

        Assert.All(files, f => Assert.False(File.Exists(f)));
    }

    // ----- The start-up line in the log -----

    [Fact]
    public async Task StartLog_SaysWhetherFfmpegWasFound()
    {
        using var folder = new TempFolder();
        var ffmpegFolder = Path.Combine(folder.Path, "my-ffmpeg");
        Directory.CreateDirectory(ffmpegFolder);
        var ffmpegFile = Path.Combine(ffmpegFolder, FfmpegLocator.ExecutableName);
        await File.WriteAllTextAsync(ffmpegFile, "pretend ffmpeg");

        // Found: one line with the version and the path, and the video tools know it.
        var found = Starter(ffmpegFolder, new FakeVideoFrameReader { Version = "ffmpeg version 9.9-fake" }, out var foundTools, out var foundLog);
        await found.RunAsync(CancellationToken.None);
        Assert.True(foundTools.FfmpegFound);
        var line = Assert.Single(foundLog.Messages);
        Assert.Equal($"Information: FFmpeg found: ffmpeg version 9.9-fake ({ffmpegFile})", line);

        // The setting is wrong: the line names the path. The PATH is not searched.
        var wrongPath = Path.Combine(folder.Path, "nothing-here");
        var wrong = Starter(wrongPath, new FakeVideoFrameReader(), out var wrongTools, out var wrongLog);
        await wrong.RunAsync(CancellationToken.None);
        Assert.False(wrongTools.FfmpegFound);
        Assert.Equal(
            $"Warning: FFmpeg not found: FfmpegPath is set to '{wrongPath}' but there is no ffmpeg there. Video posters are skipped.",
            Assert.Single(wrongLog.Messages));

        // The file is there, but it does not run like ffmpeg.
        var broken = Starter(ffmpegFolder, new FakeVideoFrameReader { VersionProblem = new InvalidOperationException("it did not answer") },
            out var brokenTools, out var brokenLog);
        await broken.RunAsync(CancellationToken.None);
        Assert.False(brokenTools.FfmpegFound);
        var brokenLine = Assert.Single(brokenLog.Messages);
        Assert.Contains("FFmpeg not found", brokenLine);
        Assert.Contains("it did not answer", brokenLine);
    }

    private static VideoToolsStarter Starter(string ffmpegPath, FakeVideoFrameReader reader, out VideoTools tools, out ListLogger<VideoToolsStarter> log)
    {
        tools = new VideoTools();
        log = new ListLogger<VideoToolsStarter>();
        var options = Options.Create(new PhotoLibraryOptions { FfmpegPath = ffmpegPath, VideoFrameTimeoutSeconds = 30 });
        return new VideoToolsStarter(tools, reader, options, log);
    }

    /// <summary>A logger that only remembers its messages as "Level: text".</summary>
    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add($"{logLevel}: {formatter(state, exception)}");
    }

    // ----- Helpers -----

    private static Task<ThumbnailBatchResult> RunBatchAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((_, services) =>
            services.GetRequiredService<ThumbnailService>().ProcessBatchAsync(CancellationToken.None));

    private static Task<ThumbnailBatchResult> RunUntilDoneAsync(ApiTestServer server) =>
        server.Factory.Services.GetRequiredService<ThumbnailJob>().RunUntilDoneAsync(CancellationToken.None);

    private static async Task<List<AssetSummary>> ListThisMonthAsync(ApiTestServer server)
    {
        var token = (await server.LoginOkAsync()).AccessToken;
        var month = DateTime.UtcNow.ToString("yyyy-MM");
        var response = await server.GetAsync($"/api/v1/assets?month={month}", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AssetPageResponse>())!.Items.ToList();
    }

    private static Task<HttpResponseMessage> SendAsync(ApiTestServer server, HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return server.Client.SendAsync(request);
    }
}
