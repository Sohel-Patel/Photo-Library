using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Uploads;
using PhotoLibrary.Server.Thumbnails;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Thumbnails;

/// <summary>The thumbnail job (step 6c): run batches until done, and run in the background.</summary>
public sealed class ThumbnailJobTests
{
    /// <summary>
    /// If the job ever loops without end, this stops it, and the test fails with
    /// OperationCanceledException instead of hanging.
    /// </summary>
    private static readonly TimeSpan NeverLongerThan = TimeSpan.FromSeconds(30);

    // ---- Running until done (no background job: the test runs it) ----

    [Fact]
    public async Task OnlyVideosPending_JobFinishesAndStops()
    {
        await using var server = await StartAsync();
        var videos = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            videos.Add(await AddAssetAsync(server, TestFiles.Mp4(DateTime.UtcNow), AssetType.Video));
        }

        var result = await RunUntilDoneAsync(server); // returns, does not loop

        Assert.Equal(0, result.Total);
        foreach (var video in videos)
        {
            Assert.Equal(ThumbStatus.Pending, (await GetAssetAsync(server, video)).ThumbStatus);
        }
    }

    [Fact]
    public async Task ManyPhotos_AreAllDoneInOneRun()
    {
        // Batches of 2, so 5 photos need 3 batches.
        await using var server = await StartAsync(new Dictionary<string, string?> { ["ThumbnailBatchSize"] = "2" });
        for (var i = 0; i < 5; i++)
        {
            await AddAssetAsync(server, TestImages.Jpeg(400, 300));
        }

        var result = await RunUntilDoneAsync(server);

        Assert.Equal(new ThumbnailBatchResult(Ready: 5, Failed: 0, TryAgainLater: 0), result);
        Assert.All(await AllAssetsAsync(server), a => Assert.Equal(ThumbStatus.Ready, a.ThumbStatus));
    }

    [Fact]
    public async Task ProblemThatMayPass_JobStopsInsteadOfTryingAgainAndAgain()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));

        // A FILE where the thumbnail FOLDER should be: the thumbnails cannot be written (like "disk full").
        var folder = server.Factory.Services.GetRequiredService<ThumbnailPaths>().GetFolder(id);
        await File.WriteAllTextAsync(folder, "in the way");

        var result = await RunUntilDoneAsync(server); // returns, does not loop

        Assert.Equal(new ThumbnailBatchResult(Ready: 0, Failed: 0, TryAgainLater: 1), result);
        Assert.Equal(ThumbStatus.Pending, (await GetAssetAsync(server, id)).ThumbStatus);
    }

    // ---- The job in the background ----

    [Fact]
    public async Task UploadedPhoto_GetsThumbnailsInTheBackground()
    {
        await using var server = new ApiTestServer(thumbnailJob: true);
        var tokens = await server.SetupAndLoginAsync();
        var tus = new TusTestClient(server.Client, tokens.AccessToken);
        var photo = TestImages.Jpeg(800, 600);

        // A normal upload. Nothing else: the upload itself wakes the job.
        var create = await tus.CreateForAsync(photo);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await tus.PatchAsync(create.Headers.Location!, 0, photo)).StatusCode);

        await WaitUntilAsync(
            async () => (await AllAssetsAsync(server)).SingleOrDefault()?.ThumbStatus == ThumbStatus.Ready,
            "the uploaded photo to be Ready");

        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal((800, 600), (asset.Width, asset.Height));
        Assert.True(File.Exists(ThumbnailPath(server, asset.Id, ThumbnailSize.Small)));
        Assert.True(File.Exists(ThumbnailPath(server, asset.Id, ThumbnailSize.Preview)));
    }

    [Fact]
    public async Task PendingPhotosFromLastRun_AreDoneAtStart()
    {
        using var storageRoot = new TempFolder(); // deleted last, after both servers are gone
        Guid id;

        // First run: the photo is saved, but the server stops before any thumbnails are made.
        await using (var firstRun = new ApiTestServer(storageRoot.Path))
        {
            Assert.Equal(HttpStatusCode.Created, (await firstRun.SetupAsync()).StatusCode);
            id = await AddAssetAsync(firstRun, TestImages.Jpeg(800, 600));
        }

        // Next start, with the job: nobody uploads or rings anything, yet the photo gets done.
        await using var secondRun = new ApiTestServer(storageRoot.Path, thumbnailJob: true);

        await WaitUntilAsync(
            async () => (await GetAssetAsync(secondRun, id)).ThumbStatus == ThumbStatus.Ready,
            "the photo from the last run to be Ready");
    }

    [Fact]
    public async Task LeftoverTempFiles_AreDeletedAtStart()
    {
        using var storageRoot = new TempFolder();
        var leftover = Path.Combine(storageRoot.Path, "thumbs", "tmp", "magick-leftover");
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        await File.WriteAllTextAsync(leftover, "left behind by a power cut");

        await using var server = new ApiTestServer(storageRoot.Path, thumbnailJob: true);

        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public async Task ServerStart_SetsImageMemoryLimitFromSettings()
    {
        await using var server = new ApiTestServer(thumbnailJob: true);

        Assert.Equal(512UL * 1024 * 1024, ImageEngine.MemoryLimitBytes); // ThumbnailMemoryLimitMb in appsettings.json
    }

    private static async Task<ThumbnailBatchResult> RunUntilDoneAsync(ApiTestServer server)
    {
        using var timeout = new CancellationTokenSource(NeverLongerThan);
        return await server.Factory.Services.GetRequiredService<ThumbnailJob>().RunUntilDoneAsync(timeout.Token);
    }
}
