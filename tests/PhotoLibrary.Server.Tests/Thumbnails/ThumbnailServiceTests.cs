using ImageMagick;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Thumbnails;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Thumbnails;

/// <summary>One batch of the thumbnail job (step 6b). The background job is in ThumbnailJobTests.</summary>
public sealed class ThumbnailServiceTests
{
    [Fact]
    public async Task PendingPhoto_GetsThumbnailsAndBecomesReady()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(3000, 2000));

        var result = await RunBatchAsync(server);

        Assert.Equal(new ThumbnailBatchResult(Ready: 1, Failed: 0, TryAgainLater: 0), result);
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, id)).ThumbStatus);
        Assert.True(File.Exists(ThumbnailPath(server, id, ThumbnailSize.Small)));
        Assert.True(File.Exists(ThumbnailPath(server, id, ThumbnailSize.Preview)));
    }

    [Fact]
    public async Task SidewaysPhoto_SavesUprightWidthAndHeight()
    {
        await using var server = await StartAsync();
        // Saved as 800 x 600 with "rotate 90°": people see it as 600 wide and 800 high.
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600, Orientation.RightTop));

        await RunBatchAsync(server);

        var asset = await GetAssetAsync(server, id);
        Assert.Equal(600, asset.Width);
        Assert.Equal(800, asset.Height);
    }

    [Fact]
    public async Task BrokenPhoto_IsFailed_OtherPhotosStillWork()
    {
        await using var server = await StartAsync();
        var broken = await AddAssetAsync(server, TestFiles.Jpeg()); // starts like a JPEG, but has no picture
        var good = await AddAssetAsync(server, TestImages.Jpeg(800, 600));

        var result = await RunBatchAsync(server);

        Assert.Equal(new ThumbnailBatchResult(Ready: 1, Failed: 1, TryAgainLater: 0), result);
        Assert.Equal(ThumbStatus.Failed, (await GetAssetAsync(server, broken)).ThumbStatus);
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, good)).ThumbStatus);
        Assert.Null((await GetAssetAsync(server, broken)).Width);
    }

    [Fact]
    public async Task BrokenPhoto_SavesWhyItFailed_GoodPhotoHasNoReason()
    {
        await using var server = await StartAsync();
        var broken = await AddAssetAsync(server, TestFiles.Jpeg());
        var good = await AddAssetAsync(server, TestImages.Jpeg(800, 600));

        await RunBatchAsync(server);

        Assert.False(string.IsNullOrWhiteSpace((await GetAssetAsync(server, broken)).ThumbError));
        Assert.Null((await GetAssetAsync(server, good)).ThumbError);
    }

    [Fact]
    public async Task MissingOriginal_IsFailed()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, fileBytes: null); // a row, but no file

        await RunBatchAsync(server);

        Assert.Equal(ThumbStatus.Failed, (await GetAssetAsync(server, id)).ThumbStatus);
    }

    [Fact]
    public async Task PathOutsideStorageRoot_IsFailed()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, fileBytes: null, relativePath: "../outside.jpg");

        await RunBatchAsync(server);

        Assert.Equal(ThumbStatus.Failed, (await GetAssetAsync(server, id)).ThumbStatus);
    }

    [Fact]
    public async Task Video_IsSkippedAndStaysPending()
    {
        await using var server = await StartAsync();
        var video = await AddAssetAsync(server, TestFiles.Mp4(DateTime.UtcNow), AssetType.Video);

        var result = await RunBatchAsync(server);

        Assert.Equal(0, result.Total); // the video was not even looked at
        Assert.Equal(ThumbStatus.Pending, (await GetAssetAsync(server, video)).ThumbStatus);
        Assert.False(File.Exists(ThumbnailPath(server, video, ThumbnailSize.Small)));
    }

    [Fact]
    public async Task FinishedPhotos_AreNotDoneAgain()
    {
        await using var server = await StartAsync();
        await AddAssetAsync(server, TestImages.Jpeg(800, 600));
        await AddAssetAsync(server, TestFiles.Jpeg()); // will fail

        await RunBatchAsync(server);
        var second = await RunBatchAsync(server);

        Assert.Equal(0, second.Total); // Ready and Failed photos are not taken again
    }

    [Fact]
    public async Task OneBatch_TakesAtMostBatchSizePhotos()
    {
        await using var server = await StartAsync(new Dictionary<string, string?> { ["ThumbnailBatchSize"] = "2" });
        for (var i = 0; i < 3; i++)
        {
            await AddAssetAsync(server, TestImages.Jpeg(400, 300));
        }

        Assert.Equal(2, (await RunBatchAsync(server)).Ready);
        Assert.Equal(1, (await RunBatchAsync(server)).Ready);
        Assert.Equal(0, (await RunBatchAsync(server)).Total);
    }

    [Fact]
    public async Task ProblemThatMayPass_KeepsPhotoPending_AndWorksLater()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));

        // A FILE where the thumbnail FOLDER should be: the thumbnails cannot be written.
        // This stands for problems like "disk full", which are not the photo's fault.
        var folder = server.Factory.Services.GetRequiredService<ThumbnailPaths>().GetFolder(id);
        await File.WriteAllTextAsync(folder, "in the way");

        var first = await RunBatchAsync(server);

        Assert.Equal(1, first.TryAgainLater);
        Assert.Equal(ThumbStatus.Pending, (await GetAssetAsync(server, id)).ThumbStatus);

        // The problem goes away: next time it works.
        File.Delete(folder);
        var second = await RunBatchAsync(server);

        Assert.Equal(1, second.Ready);
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, id)).ThumbStatus);
    }

    [Fact]
    public async Task OriginalFile_IsNotChanged()
    {
        await using var server = await StartAsync();
        var bytes = TestImages.Jpeg(3000, 2000, Orientation.RightTop);
        var id = await AddAssetAsync(server, bytes);

        await RunBatchAsync(server);

        var asset = await GetAssetAsync(server, id);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(server.StorageRoot, asset.RelativePath)));
    }

    [Fact]
    public async Task LeftoverThumbnails_AreOverwrittenOnNextRun()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));

        // A batch stopped halfway last time: the thumbnail files (and their .tmp files) are already
        // there, but the row still says Pending. Here they hold old, wrong bytes.
        var small = ThumbnailPath(server, id, ThumbnailSize.Small);
        var preview = ThumbnailPath(server, id, ThumbnailSize.Preview);
        Directory.CreateDirectory(Path.GetDirectoryName(small)!);
        foreach (var path in new[] { small, preview, small + ".tmp", preview + ".tmp" })
        {
            await File.WriteAllTextAsync(path, "left over from the last run");
        }

        var result = await RunBatchAsync(server);

        Assert.Equal(new ThumbnailBatchResult(Ready: 1, Failed: 0, TryAgainLater: 0), result);
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, id)).ThumbStatus);

        // The old bytes are gone: both files are now real WebP pictures of the right size.
        Assert.Equal("image/webp", MediaTypeDetector.Detect(await File.ReadAllBytesAsync(small))?.MimeType);
        Assert.Equal("image/webp", MediaTypeDetector.Detect(await File.ReadAllBytesAsync(preview))?.MimeType);
        Assert.Equal(400u, new MagickImageInfo(small).Width);
        Assert.Equal(800u, new MagickImageInfo(preview).Width);

        // And no .tmp files are left.
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(small)!, "*.tmp"));
    }

    // ----- Thumbnail version (task 2.1a) -----

    [Fact]
    public async Task NewPhoto_StartsWithThumbVersion0()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));

        Assert.Equal(0, (await GetAssetAsync(server, id)).ThumbVersion);
    }

    [Fact]
    public async Task MakingThumbnails_RaisesThumbVersionByOne()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));

        await RunBatchAsync(server);

        Assert.Equal(1, (await GetAssetAsync(server, id)).ThumbVersion);
    }

    [Fact]
    public async Task MakingThumbnailsAgain_RaisesThumbVersionAgain()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));
        await RunBatchAsync(server);

        // Back in the queue, as after "Rebuild all thumbnails" or a deleted thumbs folder.
        await SetPendingAsync(server, id);
        await RunBatchAsync(server);

        Assert.Equal(2, (await GetAssetAsync(server, id)).ThumbVersion);
    }

    [Fact]
    public async Task FailedThumbnail_DoesNotChangeThumbVersion()
    {
        await using var server = await StartAsync();
        var broken = await AddAssetAsync(server, TestFiles.Jpeg()); // starts like a JPEG, but has no picture

        await RunBatchAsync(server);

        Assert.Equal(0, (await GetAssetAsync(server, broken)).ThumbVersion);
    }

    [Fact]
    public async Task ProblemThatMayPass_DoesNotChangeThumbVersion()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));
        var folder = server.Factory.Services.GetRequiredService<ThumbnailPaths>().GetFolder(id);
        await File.WriteAllTextAsync(folder, "in the way"); // thumbnails cannot be written

        await RunBatchAsync(server);

        Assert.Equal(0, (await GetAssetAsync(server, id)).ThumbVersion); // nothing new was made
    }

    private static Task<int> SetPendingAsync(ApiTestServer server, Guid id) =>
        server.WithDatabaseAsync(async (db, _) =>
        {
            (await db.Assets.FindAsync(id))!.ThumbStatus = ThumbStatus.Pending;
            return await db.SaveChangesAsync();
        });

    private static Task<ThumbnailBatchResult> RunBatchAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((_, services) =>
            services.GetRequiredService<ThumbnailService>().ProcessBatchAsync(CancellationToken.None));
}
