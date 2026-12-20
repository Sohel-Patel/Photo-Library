using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Timeline;
using PhotoLibrary.Contracts.Trash;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Thumbnails;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Trash;

/// <summary>Move to trash, restore and the trash list (task 2.6a). Deleting forever is in TrashPurgeTests.</summary>
public sealed class TrashTests
{
    private static readonly DateTime December = new(2026, 12, 5, 12, 0, 0);

    // ----- Move to trash -----

    [Fact]
    public async Task MoveToTrash_WithoutAToken_Is401()
    {
        await using var server = new ApiTestServer();

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{Guid.NewGuid()}", token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task MoveToTrash_HidesThePhotoFromTheTimelineAndMonthCounts()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var adminId = await MemberIdAsync(server);
        var kept = await server.AddAssetAsync(adminId, Hash(1), takenAtLocal: December);
        var trashed = await server.AddAssetAsync(adminId, Hash(2), takenAtLocal: December);

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{trashed}", token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([new TimelineBucket("2026-12", 1)], await BucketsAsync(server, token));
        Assert.Equal([kept], await MonthIdsAsync(server, token, "2026-12"));
        Assert.NotNull((await GetAssetAsync(server, trashed)).DeletedAtUtc);
    }

    [Fact]
    public async Task MoveToTrash_TheOnlyPhotoOfAMonth_RemovesTheMonth()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var id = await server.AddAssetAsync(await MemberIdAsync(server), Hash(1), takenAtLocal: December);

        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);

        Assert.Empty(await BucketsAsync(server, token));
    }

    [Fact]
    public async Task MoveToTrash_OfAnotherUsersPhoto_IsNotFound()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var otherId = await server.CreateUserAsync("other");
        var theirs = await server.AddAssetAsync(otherId, Hash(1), takenAtLocal: December);

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{theirs}", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null((await GetAssetAsync(server, theirs)).DeletedAtUtc); // not touched
    }

    [Fact]
    public async Task MoveToTrash_OfAnUnknownId_IsNotFound()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{Guid.NewGuid()}", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MoveToTrash_Twice_KeepsTheFirstDate()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var id = await server.AddAssetAsync(await MemberIdAsync(server), Hash(1), takenAtLocal: December);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
        var firstDate = (await GetAssetAsync(server, id)).DeletedAtUtc;

        server.Clock.Advance(TimeSpan.FromDays(2));
        token = (await server.LoginOkAsync()).AccessToken; // the old access token ran out (15 minutes)
        var second = await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);

        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(firstDate, (await GetAssetAsync(server, id)).DeletedAtUtc); // its 30 days do not start again
    }

    [Fact]
    public async Task MoveToTrash_KeepsTheFileOnDisk()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300));
        var file = Path.Combine(server.StorageRoot, (await GetAssetAsync(server, id)).RelativePath);

        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);

        Assert.True(File.Exists(file));
    }

    // ----- Restore -----

    [Fact]
    public async Task Restore_BringsThePhotoBackInItsMonth()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300), deletedAtUtc: DateTime.UtcNow);
        var month = TimelineMonthOf((await GetAssetAsync(server, id)).TakenAtLocal);
        Assert.Empty(await BucketsAsync(server, token));

        var response = await SendAsync(server, HttpMethod.Post, $"/api/v1/assets/{id}/restore", token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([new TimelineBucket(month, 1)], await BucketsAsync(server, token));
        Assert.Null((await GetAssetAsync(server, id)).DeletedAtUtc);
    }

    [Fact]
    public async Task Restore_OfAPhotoNotInTheTrash_ChangesNothing()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300));

        var response = await SendAsync(server, HttpMethod.Post, $"/api/v1/assets/{id}/restore", token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null((await GetAssetAsync(server, id)).DeletedAtUtc);
    }

    [Fact]
    public async Task Restore_AfterDeleteForeverStarted_IsRefused()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300), deletedAtUtc: DateTime.UtcNow);
        await MarkForPurgeAsync(server, id);

        var response = await SendAsync(server, HttpMethod.Post, $"/api/v1/assets/{id}/restore", token);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.NotNull((await GetAssetAsync(server, id)).DeletedAtUtc); // still in the trash
    }

    [Fact]
    public async Task Restore_WhenTheFileIsGone_IsRefused()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var id = await AddAssetAsync(server, fileBytes: null, deletedAtUtc: DateTime.UtcNow); // a row, no file

        var response = await SendAsync(server, HttpMethod.Post, $"/api/v1/assets/{id}/restore", token);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.NotNull((await GetAssetAsync(server, id)).DeletedAtUtc);
    }

    [Fact]
    public async Task Restore_OfAnotherUsersPhoto_IsNotFound()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var otherId = await server.CreateUserAsync("other");
        var theirs = await server.AddAssetAsync(otherId, Hash(1), inTrash: true, takenAtLocal: December);

        var response = await SendAsync(server, HttpMethod.Post, $"/api/v1/assets/{theirs}/restore", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotNull((await GetAssetAsync(server, theirs)).DeletedAtUtc);
    }

    // ----- The trash list -----

    [Fact]
    public async Task TrashList_ShowsNewestDeletedFirst_WithDaysLeft()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var adminId = await MemberIdAsync(server);
        var first = await server.AddAssetAsync(adminId, Hash(1), takenAtLocal: December);
        var second = await server.AddAssetAsync(adminId, Hash(2), takenAtLocal: December);
        await server.AddAssetAsync(adminId, Hash(3), takenAtLocal: December); // stays in the timeline

        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{first}", token);
        server.Clock.Advance(TimeSpan.FromDays(1));
        token = (await server.LoginOkAsync()).AccessToken; // the old access token ran out (15 minutes)
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{second}", token)).StatusCode);
        server.Clock.Advance(TimeSpan.FromHours(1));
        token = (await server.LoginOkAsync()).AccessToken;

        var page = await TrashPageAsync(server, token);

        Assert.Equal([second, first], page.Items.Select(i => i.Asset.Id));
        Assert.Equal([29, 28], page.Items.Select(i => i.DaysLeft)); // 29 days 23 h, and 28 days 23 h
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(30, page.TrashDays);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task TrashList_HasPages()
    {
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?> { ["AssetPageSize"] = "2" });
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var adminId = await MemberIdAsync(server);
        var ids = new List<Guid>();
        for (var i = 1; i <= 5; i++)
        {
            var id = await server.AddAssetAsync(adminId, Hash(i), takenAtLocal: December);
            await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
            ids.Add(id);
            server.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await TrashPageAsync(server, token, cursor);
            Assert.True(page.Items.Count <= 2);
            Assert.Equal(5, page.TotalCount);
            seen.AddRange(page.Items.Select(i => i.Asset.Id));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(3, pages);
        ids.Reverse(); // the one moved to the trash last comes first
        Assert.Equal(ids, seen);
    }

    [Fact]
    public async Task TrashList_ShowsOnlyMyItems()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var mine = await server.AddAssetAsync(await MemberIdAsync(server), Hash(1), inTrash: true, takenAtLocal: December);
        var otherId = await server.CreateUserAsync("other");
        await server.AddAssetAsync(otherId, Hash(2), inTrash: true, takenAtLocal: December);

        var page = await TrashPageAsync(server, token);

        Assert.Equal([mine], page.Items.Select(i => i.Asset.Id));
        Assert.Equal(1, page.TotalCount);
    }

    [Fact]
    public async Task TrashList_HidesItemsBeingDeletedForever()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var adminId = await MemberIdAsync(server);
        var shown = await server.AddAssetAsync(adminId, Hash(1), inTrash: true, takenAtLocal: December);
        var beingDeleted = await server.AddAssetAsync(adminId, Hash(2), inTrash: true, takenAtLocal: December);
        await MarkForPurgeAsync(server, beingDeleted);

        var page = await TrashPageAsync(server, token);

        Assert.Equal([shown], page.Items.Select(i => i.Asset.Id));
        Assert.Equal(1, page.TotalCount);
    }

    [Fact]
    public async Task TrashList_ItemsHaveWorkingLinks()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var bytes = TestImages.Jpeg(400, 300);
        await AddAssetAsync(server, bytes, deletedAtUtc: DateTime.UtcNow);

        var item = Assert.Single((await TrashPageAsync(server, token)).Items);
        var original = await server.Client.GetAsync(item.Asset.Urls.Original); // signed link, no token

        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task TrashList_WithABadCursor_Is400()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;

        var response = await server.GetAsync("/api/v1/trash?cursor=nonsense", token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ----- Thumbnail job -----

    [Fact]
    public async Task ThumbnailJob_SkipsPhotosInTheTrash()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300), deletedAtUtc: DateTime.UtcNow);

        await server.WithDatabaseAsync((_, services) =>
            services.GetRequiredService<ThumbnailService>().ProcessBatchAsync(CancellationToken.None));

        Assert.Equal(ThumbStatus.Pending, (await GetAssetAsync(server, id)).ThumbStatus);
    }

    [Fact]
    public async Task Restore_WakesTheThumbnailJob()
    {
        // The real background job runs. Its own timer waits 10 minutes, so only the restore can wake it in time.
        await using var server = await StartAsync(thumbnailJob: true);
        var token = (await server.LoginOkAsync()).AccessToken;
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300), deletedAtUtc: DateTime.UtcNow);

        await SendAsync(server, HttpMethod.Post, $"/api/v1/assets/{id}/restore", token);

        await WaitUntilAsync(
            async () => (await GetAssetAsync(server, id)).ThumbStatus == ThumbStatus.Ready,
            "the restored photo gets its thumbnails");
    }

    // ----- Helpers -----

    private static Task<HttpResponseMessage> SendAsync(ApiTestServer server, HttpMethod method, string path, string? token)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return server.Client.SendAsync(request);
    }

    private static async Task<TrashPageResponse> TrashPageAsync(ApiTestServer server, string token, string? cursor = null)
    {
        var path = cursor is null ? "/api/v1/trash" : $"/api/v1/trash?cursor={cursor}";
        var response = await server.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TrashPageResponse>())!;
    }

    private static async Task<IReadOnlyList<TimelineBucket>> BucketsAsync(ApiTestServer server, string token)
    {
        var response = await server.GetAsync("/api/v1/timeline/buckets", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TimelineBucketsResponse>())!.Buckets;
    }

    private static async Task<IReadOnlyList<Guid>> MonthIdsAsync(ApiTestServer server, string token, string month)
    {
        var response = await server.GetAsync($"/api/v1/assets?month={month}", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AssetPageResponse>())!.Items.Select(i => i.Id).ToList();
    }

    /// <summary>Sets the "delete forever has begun" note straight in the database.</summary>
    internal static Task MarkForPurgeAsync(ApiTestServer server, Guid id) =>
        server.WithDatabaseAsync((db, _) => db.Assets
            .Where(a => a.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.PurgeRequestedAtUtc, DateTime.UtcNow)));

    private static string TimelineMonthOf(DateTime takenAtLocal) => new TimelineMonth(takenAtLocal.Year, takenAtLocal.Month).ToString();

    private static Task<Guid> MemberIdAsync(ApiTestServer server) => server.GetUserIdAsync(ApiTestServer.MemberName);

    /// <summary>A made-up SHA-256 hash; a different number gives a different hash.</summary>
    private static string Hash(int number) => number.ToString("x").PadLeft(64, '0');
}
