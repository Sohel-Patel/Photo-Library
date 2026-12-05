using System.Net;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Thumbnails;

namespace PhotoLibrary.Server.Tests.Thumbnails;

/// <summary>One batch of the thumbnail job (step 6b). The job that runs it in the background comes in 6c.</summary>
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

    // ---- helpers ----

    /// <summary>A server with the admin user created.</summary>
    private static async Task<ApiTestServer> StartAsync(IDictionary<string, string?>? extraSettings = null)
    {
        var server = new ApiTestServer(extraSettings: extraSettings);
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync()).StatusCode);
        return server;
    }

    /// <summary>
    /// Puts a file in the library and a Pending row in the database, as if it had been uploaded.
    /// With <paramref name="fileBytes"/> null, only the row is made.
    /// </summary>
    private static async Task<Guid> AddAssetAsync(
        ApiTestServer server, byte[]? fileBytes, AssetType type = AssetType.Photo, string? relativePath = null)
    {
        var id = Guid.NewGuid();
        relativePath ??= $"library/admin/2026/12/{id}.{(type == AssetType.Photo ? "jpg" : "mp4")}";

        if (fileBytes is not null)
        {
            var fullPath = Path.Combine(server.StorageRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllBytesAsync(fullPath, fileBytes);
        }

        var ownerId = await server.GetUserIdAsync(ApiTestServer.AdminName);
        var now = DateTime.UtcNow;
        await server.WithDatabaseAsync(async (db, _) =>
        {
            db.Assets.Add(new Asset
            {
                Id = id,
                OwnerId = ownerId,
                Sha256 = id.ToString("N"), // only has to be different for each asset
                OriginalFileName = Path.GetFileName(relativePath),
                RelativePath = relativePath,
                Type = type,
                MimeType = type == AssetType.Photo ? "image/jpeg" : "video/mp4",
                SizeBytes = fileBytes?.Length ?? 0,
                TakenAtUtc = now,
                TakenAtLocal = now,
                TakenAtSource = DateSource.UploadTime,
                ThumbStatus = ThumbStatus.Pending,
                UploadedAtUtc = now,
            });
            return await db.SaveChangesAsync();
        });

        return id;
    }

    private static Task<ThumbnailBatchResult> RunBatchAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((_, services) =>
            services.GetRequiredService<ThumbnailService>().ProcessBatchAsync(CancellationToken.None));

    private static Task<Asset> GetAssetAsync(ApiTestServer server, Guid id) =>
        server.WithDatabaseAsync((db, _) => db.Assets.AsNoTracking().SingleAsync(a => a.Id == id));

    private static string ThumbnailPath(ApiTestServer server, Guid id, ThumbnailSize size) =>
        server.Factory.Services.GetRequiredService<ThumbnailPaths>().GetPath(id, size);
}
