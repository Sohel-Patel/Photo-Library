using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Trash;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Uploads;
using PhotoLibrary.Server.Thumbnails;
using PhotoLibrary.Server.Trash;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Trash;

/// <summary>
/// Delete forever, Empty trash and the automatic removal (task 2.6b). These tests delete real files, but only
/// inside each test server's own temporary storage folder.
/// </summary>
public sealed class TrashPurgeTests
{
    // ----- Delete forever -----

    [Fact]
    public async Task DeleteForever_RemovesTheFileThumbnailsAndRow()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddReadyPhotoAsync(server);
        var files = FilesOf(server, await GetAssetAsync(server, id));
        Assert.All(files, f => Assert.True(File.Exists(f)));
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token); // to the trash first

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.All(files, f => Assert.False(File.Exists(f))); // original, small and preview
        Assert.False(await RowExistsAsync(server, id));
    }

    [Fact]
    public async Task DeleteForever_OfAPhotoNotInTheTrash_IsNotFoundAndDeletesNothing()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddReadyPhotoAsync(server); // in the timeline, not in the trash
        var files = FilesOf(server, await GetAssetAsync(server, id));

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.All(files, f => Assert.True(File.Exists(f)));
        var asset = await GetAssetAsync(server, id);
        Assert.Null(asset.DeletedAtUtc);
        Assert.Null(asset.PurgeRequestedAtUtc);
    }

    [Fact]
    public async Task DeleteForever_OfAnotherUsersPhoto_IsNotFound()
    {
        await using var server = await StartAsync();
        await server.CreateUserAsync("other");
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300), deletedAtUtc: DateTime.UtcNow); // the admin's
        var file = OriginalPath(server, await GetAssetAsync(server, id));
        var otherToken = await OtherUserTokenAsync(server);

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", otherToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(File.Exists(file));
        Assert.Null((await GetAssetAsync(server, id)).PurgeRequestedAtUtc);
    }

    [Fact]
    public async Task DeleteForever_FreesTheSpaceForTheStorageLimit()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        await server.SetQuotaAsync(await MemberIdAsync(server), quotaBytes: 200 * 1024);
        var id = await AddAssetAsync(server, RandomNumberGenerator.GetBytes(150 * 1024), deletedAtUtc: DateTime.UtcNow);
        var tus = new TusTestClient(server.Client, token);
        var newPhoto = RandomNumberGenerator.GetBytes(100 * 1024);

        // 150 KB in the trash + 100 KB new = more than 200 KB: refused, the trash still counts.
        Assert.Equal(HttpStatusCode.InsufficientStorage, (await tus.CreateForAsync(newPhoto)).StatusCode);

        await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);

        Assert.Equal(HttpStatusCode.Created, (await tus.CreateForAsync(newPhoto)).StatusCode);
    }

    [Fact]
    public async Task MovingToTrash_DoesNotFreeSpace()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        await server.SetQuotaAsync(await MemberIdAsync(server), quotaBytes: 200 * 1024);
        var id = await AddAssetAsync(server, RandomNumberGenerator.GetBytes(150 * 1024));
        var tus = new TusTestClient(server.Client, token);

        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);

        Assert.Equal(HttpStatusCode.InsufficientStorage,
            (await tus.CreateForAsync(RandomNumberGenerator.GetBytes(100 * 1024))).StatusCode);
    }

    [Fact]
    public async Task DeleteForever_ThenTheSamePhoto_IsNotUploadedAgain()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var photo = TestImages.Jpeg(400, 300);
        var hash = Convert.ToHexStringLower(SHA256.HashData(photo));
        var id = await UploadAsync(server, token, photo);

        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
        Assert.Empty(await MissingAsync(server, token, hash)); // in the trash: "already backed up"

        await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);
        // Gone, but remembered (task 3.6): not "missing", so the phone does not upload it again, and the server
        // refuses it if a client tries anyway.
        Assert.Empty(await MissingAsync(server, token, hash));
        var create = await new TusTestClient(server.Client, token).CreateForAsync(photo);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Empty(await AllAssetsAsync(server));
    }

    // ----- Empty trash -----

    [Fact]
    public async Task EmptyTrash_RemovesEveryTrashedItemOfThisUserOnly()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var trashed1 = await AddAssetAsync(server, TestImages.Jpeg(400, 300), deletedAtUtc: DateTime.UtcNow);
        var trashed2 = await AddAssetAsync(server, TestImages.Jpeg(400, 300), deletedAtUtc: DateTime.UtcNow);
        var kept = await AddAssetAsync(server, TestImages.Jpeg(400, 300)); // in the timeline
        var otherId = await server.CreateUserAsync("other");
        var othersTrashed = await AddOtherUsersTrashedPhotoAsync(server, otherId);
        var trashedFiles = new[]
        {
            OriginalPath(server, await GetAssetAsync(server, trashed1)),
            OriginalPath(server, await GetAssetAsync(server, trashed2)),
        };

        var response = await SendAsync(server, HttpMethod.Post, "/api/v1/trash/empty", token);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(2, (await response.Content.ReadFromJsonAsync<EmptyTrashResponse>())!.Count);
        Assert.Equal(0, (await TrashPageAsync(server, token)).TotalCount); // gone from the list at once

        await WaitUntilAsync(
            async () => !await RowExistsAsync(server, trashed1) && !await RowExistsAsync(server, trashed2),
            "the background pass deletes both items");
        Assert.All(trashedFiles, f => Assert.False(File.Exists(f)));

        // Not touched: the photo in the timeline, and the other user's trash.
        Assert.True(File.Exists(OriginalPath(server, await GetAssetAsync(server, kept))));
        var others = await GetAssetAsync(server, othersTrashed);
        Assert.Null(others.PurgeRequestedAtUtc);
        Assert.True(File.Exists(OriginalPath(server, others)));
    }

    // ----- Automatic removal after TrashDays -----

    [Fact]
    public async Task ItemsOlderThan30Days_AreRemovedWhenTheServerStarts()
    {
        using var storageRoot = new TempFolder();
        Guid id;
        string[] files;
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            Assert.Equal(HttpStatusCode.Created, (await first.SetupAsync()).StatusCode);
            id = await AddReadyPhotoAsync(first);
            files = FilesOf(first, await GetAssetAsync(first, id));
            await PutInTrashAsync(first, id, DateTime.UtcNow.AddDays(-31)); // the server was off for a month
        }

        await using var second = new ApiTestServer(storageRoot.Path); // the first pass runs before it answers

        Assert.False(await RowExistsAsync(second, id));
        Assert.All(files, f => Assert.False(File.Exists(f)));
    }

    [Fact]
    public async Task ItemsOlderThan30Days_AreRemovedByTheHourlyPass()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300));
        var file = OriginalPath(server, await GetAssetAsync(server, id));
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);

        server.Clock.Advance(TimeSpan.FromDays(30) + TimeSpan.FromMinutes(1)); // the timer fires, and 30 days are over

        await WaitUntilAsync(async () => !await RowExistsAsync(server, id), "the timer's pass deletes the item");
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task ItemsYoungerThan30Days_StayInTheTrash()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300));
        var file = OriginalPath(server, await GetAssetAsync(server, id));
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
        server.Clock.Advance(TimeSpan.FromDays(29));

        var result = await Purger(server).RunPassAsync(CancellationToken.None);

        Assert.Equal(0, result.Due);
        Assert.True(await RowExistsAsync(server, id));
        Assert.Null((await GetAssetAsync(server, id)).PurgeRequestedAtUtc);
        Assert.True(File.Exists(file));
    }

    // ----- Power cuts and restarts -----

    [Fact]
    public async Task PowerCutRightAfterTheNote_IsFinishedAtTheNextStart()
    {
        using var storageRoot = new TempFolder();
        Guid id;
        string[] files;
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            Assert.Equal(HttpStatusCode.Created, (await first.SetupAsync()).StatusCode);
            id = await AddReadyPhotoAsync(first);
            files = FilesOf(first, await GetAssetAsync(first, id));
            await PutInTrashAsync(first, id, DateTime.UtcNow);
            await TrashTests.MarkForPurgeAsync(first, id); // the note was saved, then the power went off
        }

        await using var second = new ApiTestServer(storageRoot.Path);

        Assert.False(await RowExistsAsync(second, id));
        Assert.All(files, f => Assert.False(File.Exists(f)));
    }

    [Fact]
    public async Task PowerCutAfterTheFileWasDeleted_IsFinishedAtTheNextStart()
    {
        using var storageRoot = new TempFolder();
        Guid id;
        string[] files;
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            Assert.Equal(HttpStatusCode.Created, (await first.SetupAsync()).StatusCode);
            id = await AddReadyPhotoAsync(first);
            files = FilesOf(first, await GetAssetAsync(first, id));
            await PutInTrashAsync(first, id, DateTime.UtcNow);
            await TrashTests.MarkForPurgeAsync(first, id);
            File.Delete(files[0]); // step 3 done (the original), then the power went off
        }

        await using var second = new ApiTestServer(storageRoot.Path);

        Assert.False(await RowExistsAsync(second, id));
        Assert.All(files, f => Assert.False(File.Exists(f))); // the thumbnails were finished too
    }

    [Fact]
    public async Task StartupCheck_DoesNotBringBackAPurgedPhoto()
    {
        using var storageRoot = new TempFolder();
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            Assert.Equal(HttpStatusCode.Created, (await first.SetupAsync()).StatusCode);
            var token = await TokenAsync(first);
            var id = await AddReadyPhotoAsync(first);
            await SendAsync(first, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
            await SendAsync(first, HttpMethod.Delete, $"/api/v1/trash/{id}", token);
        }

        await using var second = new ApiTestServer(storageRoot.Path); // the startup check walks library/ again

        Assert.Empty(await AllAssetsAsync(second));
        Assert.Empty(Directory.GetFiles(Path.Combine(second.StorageRoot, "library"), "*", SearchOption.AllDirectories));
    }

    // ----- Safety rules -----

    [Fact]
    public async Task LockedFile_KeepsTheRow_AndIsRetriedLater()
    {
        // Only Windows refuses to delete a file that another program has open (Linux and macOS allow it).
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddReadyPhotoAsync(server);
        var files = FilesOf(server, await GetAssetAsync(server, id));
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);

        await using (new FileStream(files[0], FileMode.Open, FileAccess.Read, FileShare.Read)) // "open in another program"
        {
            var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode); // for the user it is gone ...
            Assert.Equal(0, (await TrashPageAsync(server, token)).TotalCount);
            Assert.True(await RowExistsAsync(server, id)); // ... but the row and the note stay
            Assert.NotNull((await GetAssetAsync(server, id)).PurgeRequestedAtUtc);
            Assert.All(files, f => Assert.True(File.Exists(f))); // nothing deleted: the original came first and failed
        }

        var result = await Purger(server).RunPassAsync(CancellationToken.None); // the program closed the file

        Assert.Equal(1, result.Deleted);
        Assert.False(await RowExistsAsync(server, id));
        Assert.All(files, f => Assert.False(File.Exists(f)));
    }

    [Fact]
    public async Task FileUsedByAnotherRow_IsNeverDeleted()
    {
        await using var server = await StartAsync();
        var bytes = TestImages.Jpeg(400, 300);
        var trashed = await AddAssetAsync(server, bytes, deletedAtUtc: DateTime.UtcNow);
        var sharedPath = (await GetAssetAsync(server, trashed)).RelativePath;
        var other = await AddAssetAsync(server, fileBytes: null, relativePath: sharedPath); // same file, in the timeline
        await TrashTests.MarkForPurgeAsync(server, trashed);

        var result = await Purger(server).RunPassAsync(CancellationToken.None);

        Assert.Equal(1, result.Deleted);
        Assert.False(await RowExistsAsync(server, trashed)); // our row goes ...
        Assert.True(File.Exists(Path.Combine(server.StorageRoot, sharedPath))); // ... the shared file stays
        Assert.True(await RowExistsAsync(server, other));
    }

    [Fact]
    public async Task FileWithAnotherSize_IsNotOurs_AndIsKept()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300), deletedAtUtc: DateTime.UtcNow);
        var file = OriginalPath(server, await GetAssetAsync(server, id));
        await File.WriteAllBytesAsync(file, RandomNumberGenerator.GetBytes(10)); // another file took its place
        await TrashTests.MarkForPurgeAsync(server, id);

        await Purger(server).RunPassAsync(CancellationToken.None);

        Assert.True(File.Exists(file));
        Assert.False(await RowExistsAsync(server, id));
    }

    [Theory]
    [InlineData("data/keep-me.txt")] // inside the storage root, but not in library/ (the database lives in data/)
    [InlineData("../keep-me-{0}.txt")] // outside the storage root
    public async Task PathOutsideTheLibrary_IsNeverDeleted(string pathPattern)
    {
        await using var server = await StartAsync();
        var relativePath = string.Format(pathPattern, Guid.NewGuid().ToString("N"));
        var fullPath = Path.GetFullPath(Path.Combine(server.StorageRoot, relativePath));
        await File.WriteAllTextAsync(fullPath, "must survive");
        try
        {
            var id = await AddAssetAsync(server, fileBytes: null, relativePath: relativePath, deletedAtUtc: DateTime.UtcNow);
            await server.WithDatabaseAsync((db, _) => db.Assets.Where(a => a.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.SizeBytes, new FileInfo(fullPath).Length)));
            await TrashTests.MarkForPurgeAsync(server, id);

            var result = await Purger(server).RunPassAsync(CancellationToken.None);

            Assert.True(File.Exists(fullPath));
            Assert.Equal(1, result.Waiting);
            Assert.True(await RowExistsAsync(server, id)); // kept, with its note, and a warning in the log
        }
        finally
        {
            File.Delete(fullPath); // our own test file (the "outside" one is in the shared tests folder)
        }
    }

    [Fact]
    public async Task Database_UsesFullSynchronousMode()
    {
        // FULL: a finished database write survives a power cut. The note must be safe on disk BEFORE a file goes.
        await using var server = await StartAsync();

        var mode = await server.WithDatabaseAsync(async (db, _) =>
        {
            await db.Database.OpenConnectionAsync();
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "PRAGMA synchronous";
                return Convert.ToInt64(await command.ExecuteScalarAsync());
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        });

        Assert.Equal(2, mode); // 0 = OFF, 1 = NORMAL, 2 = FULL
    }

    // ----- Helpers -----

    /// <summary>A photo with a real file and real thumbnails (Ready), in the timeline.</summary>
    private static async Task<Guid> AddReadyPhotoAsync(ApiTestServer server)
    {
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));
        await server.WithDatabaseAsync((_, services) =>
            services.GetRequiredService<ThumbnailService>().ProcessBatchAsync(CancellationToken.None));
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, id)).ThumbStatus);
        return id;
    }

    private static async Task<Guid> AddOtherUsersTrashedPhotoAsync(ApiTestServer server, Guid otherId)
    {
        var id = await AddAssetAsync(server, TestImages.Jpeg(300, 200),
            relativePath: $"library/other/2026/12/{Guid.NewGuid()}.jpg", deletedAtUtc: DateTime.UtcNow);
        await server.WithDatabaseAsync((db, _) => db.Assets.Where(a => a.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.OwnerId, otherId)));
        return id;
    }

    private static Task PutInTrashAsync(ApiTestServer server, Guid id, DateTime deletedAtUtc) =>
        server.WithDatabaseAsync((db, _) => db.Assets.Where(a => a.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.DeletedAtUtc, deletedAtUtc)));

    /// <summary>The original, the small and the preview thumbnail, in that order.</summary>
    private static string[] FilesOf(ApiTestServer server, PhotoLibrary.Data.Entities.Asset asset) =>
    [
        OriginalPath(server, asset),
        ThumbnailPath(server, asset.Id, ThumbnailSize.Small),
        ThumbnailPath(server, asset.Id, ThumbnailSize.Preview),
    ];

    private static string OriginalPath(ApiTestServer server, PhotoLibrary.Data.Entities.Asset asset) =>
        Path.Combine(server.StorageRoot, asset.RelativePath);

    private static Task<bool> RowExistsAsync(ApiTestServer server, Guid id) =>
        server.WithDatabaseAsync((db, _) => db.Assets.AnyAsync(a => a.Id == id));

    private static TrashPurger Purger(ApiTestServer server) => server.Factory.Services.GetRequiredService<TrashPurger>();

    private static async Task<Guid> UploadAsync(ApiTestServer server, string token, byte[] photo)
    {
        var before = (await AllAssetsAsync(server)).Select(a => a.Id).ToHashSet();
        var tus = new TusTestClient(server.Client, token);
        var create = await tus.CreateForAsync(photo);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        await tus.PatchAsync(create.Headers.Location!, 0, photo);
        return Assert.Single(await AllAssetsAsync(server), a => !before.Contains(a.Id)).Id;
    }

    private static async Task<IReadOnlyList<string>> MissingAsync(ApiTestServer server, string token, string hash)
    {
        var response = await server.CheckAssetsAsync(token, hash);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AssetCheckResponse>())!.Missing;
    }

    private static async Task<TrashPageResponse> TrashPageAsync(ApiTestServer server, string token)
    {
        var response = await server.GetAsync("/api/v1/trash", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TrashPageResponse>())!;
    }

    private static Task<HttpResponseMessage> SendAsync(ApiTestServer server, HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return server.Client.SendAsync(request);
    }

    private static async Task<string> TokenAsync(ApiTestServer server) => (await server.LoginOkAsync()).AccessToken;

    private static async Task<string> OtherUserTokenAsync(ApiTestServer server)
    {
        var response = await server.LoginAsync(userName: "other", password: "another long password");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PhotoLibrary.Contracts.Auth.TokenResponse>())!.AccessToken;
    }

    private static Task<Guid> MemberIdAsync(ApiTestServer server) => server.GetUserIdAsync(ApiTestServer.MemberName);
}
