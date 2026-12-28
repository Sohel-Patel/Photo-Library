using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Timeline;
using PhotoLibrary.Contracts.Trash;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Trash;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Trash;

/// <summary>Many items to the trash and back in one request (task 5.1b). One item at a time is in TrashTests.</summary>
public sealed class ManyAssetsTests
{
    private const string TrashPath = "/api/v1/assets/trash";
    private const string RestorePath = "/api/v1/assets/restore";
    private static readonly DateTime December = new(2026, 12, 5, 12, 0, 0);

    // ----- Many to the trash -----

    [Fact]
    public async Task ManyPhotos_GoToTheTrash_InOneRequest()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var ids = await AddManyAsync(server, 5);
        var kept = await server.AddAssetAsync(await MemberIdAsync(server), Hash(100), takenAtLocal: December);

        var answer = await TrashOkAsync(server, token, ids);

        Assert.Equal(ids, answer.InTrash); // in the order they were sent
        Assert.Equal(30, answer.TrashDays); // the app says it when Undo does not work
        Assert.Empty(answer.NotFound);
        Assert.Equal([new TimelineBucket("2026-12", 1)], (await BucketsAsync(server, token)).Buckets);
        Assert.Null((await GetAssetAsync(server, kept)).DeletedAtUtc);
        var dates = (await AllAssetsAsync(server)).Where(a => a.Id != kept).Select(a => a.DeletedAtUtc).Distinct();
        Assert.NotNull(Assert.Single(dates)); // all have the same date
    }

    [Fact]
    public async Task AskingTwice_KeepsTheFirstDate()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var ids = await AddManyAsync(server, 2);
        await TrashOkAsync(server, token, ids);
        var firstDate = (await GetAssetAsync(server, ids[0])).DeletedAtUtc;

        server.Clock.Advance(TimeSpan.FromDays(2));
        token = (await server.LoginOkAsync()).AccessToken; // the old access token ran out (15 minutes)
        var second = await TrashOkAsync(server, token, ids);

        Assert.Equal(ids, second.InTrash);
        Assert.Equal(firstDate, (await GetAssetAsync(server, ids[0])).DeletedAtUtc); // its 30 days do not start again
    }

    // ----- Whose photos -----

    [Fact]
    public async Task AnotherUsersPhoto_IsNotTouched_AndLooksLikeAnUnknownOne()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var otherId = await server.CreateUserAsync("other");
        var theirs = await server.AddAssetAsync(otherId, Hash(1), takenAtLocal: December);
        var theirsInTrash = await server.AddAssetAsync(otherId, Hash(2), inTrash: true, takenAtLocal: December);
        var unknown = Guid.NewGuid();

        var trash = await TrashOkAsync(server, token, [theirs, unknown]);
        var restore = await RestoreOkAsync(server, token, [theirsInTrash, unknown]);

        Assert.Empty(trash.InTrash);
        Assert.Equal([theirs, unknown], trash.NotFound); // no difference between the two
        Assert.Empty(restore.Restored);
        Assert.Equal([new(theirsInTrash, "NotFound"), new(unknown, "NotFound")], restore.NotRestored);
        Assert.Null((await GetAssetAsync(server, theirs)).DeletedAtUtc);
        Assert.NotNull((await GetAssetAsync(server, theirsInTrash)).DeletedAtUtc);
    }

    [Fact]
    public async Task MixOfMineAndSomeoneElses_MovesOnlyMine()
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var mine = await AddManyAsync(server, 2);
        var theirs = await server.AddAssetAsync(await server.CreateUserAsync("other"), Hash(100), takenAtLocal: December);

        var answer = await TrashOkAsync(server, token, [mine[0], theirs, mine[1]]);

        Assert.Equal(mine, answer.InTrash);
        Assert.Equal([theirs], answer.NotFound);
        Assert.Null((await GetAssetAsync(server, theirs)).DeletedAtUtc);
    }

    [Theory]
    [InlineData(TrashPath)]
    [InlineData(RestorePath)]
    public async Task TheAdmin_GetsForbidden(string path)
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAdminAsync()).AccessToken;
        var id = await server.AddAssetAsync(await MemberIdAsync(server), Hash(1), takenAtLocal: December);

        var response = await PostAsync(server, path, token, [id]);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null((await GetAssetAsync(server, id)).DeletedAtUtc);
    }

    [Theory]
    [InlineData(TrashPath)]
    [InlineData(RestorePath)]
    public async Task WithoutLogin_IsRefused(string path)
    {
        await using var server = new ApiTestServer();

        var response = await PostAsync(server, path, token: null, [Guid.NewGuid()]);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ----- The list of ids -----

    [Theory]
    [InlineData(TrashPath, """{ "ids": [] }""")]
    [InlineData(RestorePath, """{ "ids": [] }""")]
    [InlineData(TrashPath, "{}")]
    [InlineData(TrashPath, """{ "ids": null }""")]
    [InlineData(TrashPath, """{ "ids": ["not an id"] }""")]
    public async Task EmptyList_IsRefused(string path, string body)
    {
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;

        var response = await PostAsync(server, path, token, new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TooManyItems_AreRefused_AndNothingChanges()
    {
        await using var server = new ApiTestServer(extraSettings: Limit(3));
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var ids = await AddManyAsync(server, 4);
        var trashed = await server.AddAssetAsync(await MemberIdAsync(server), Hash(100), inTrash: true, takenAtLocal: December);

        var trash = await PostAsync(server, TrashPath, token, ids);
        var restore = await PostAsync(server, RestorePath, token, [trashed, .. ids.Take(3)]);

        Assert.Equal(HttpStatusCode.BadRequest, trash.StatusCode);
        Assert.Contains("Send at most 3 items at a time, not 4.", await trash.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, restore.StatusCode);
        Assert.Equal([trashed], await InTrashAsync(server));
    }

    [Fact]
    public async Task ExactlyTheLimit_Works()
    {
        // The real limit from appsettings.json, with 1,000 real rows.
        await using var server = new ApiTestServer();
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var ids = await AddManyAsync(server, 1000);
        Assert.Equal(1000, (await BucketsAsync(server, token)).MaxAssetsPerChange);

        var trash = await TrashOkAsync(server, token, ids);

        Assert.Equal(ids, trash.InTrash);
        Assert.Equal(1000, (await InTrashAsync(server)).Count);

        var oneMore = await PostAsync(server, TrashPath, token, [.. ids, Guid.NewGuid()]);
        Assert.Equal(HttpStatusCode.BadRequest, oneMore.StatusCode);
    }

    [Fact]
    public async Task SameIdTwice_CountsOnce()
    {
        await using var server = new ApiTestServer(extraSettings: Limit(2));
        var token = (await server.SetupAndLoginAsync()).AccessToken;
        var ids = await AddManyAsync(server, 2);

        var answer = await TrashOkAsync(server, token, [ids[0], ids[1], ids[0]]); // 3 in the list, but 2 items

        Assert.Equal(ids, answer.InTrash);
    }

    // ----- Many back -----

    [Fact]
    public async Task ManyPhotos_ComeBack_InOneRequest()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            ids.Add(await AddAssetAsync(server, TestImages.Jpeg(40, 30)));
        }
        await TrashOkAsync(server, token, ids);
        Assert.Empty((await BucketsAsync(server, token)).Buckets);

        var answer = await RestoreOkAsync(server, token, ids);
        var again = await RestoreOkAsync(server, token, ids); // the answer was lost: asking again is fine

        Assert.Equal(ids, answer.Restored);
        Assert.Empty(answer.NotRestored);
        Assert.Equal(ids, again.Restored);
        Assert.Equal(4, Assert.Single((await BucketsAsync(server, token)).Buckets).Count);
    }

    [Fact]
    public async Task RestoreMany_SaysWhichOnesCouldNotComeBack()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var good = await AddAssetAsync(server, TestImages.Jpeg(40, 30), deletedAtUtc: DateTime.UtcNow);
        var fileGone = await AddAssetAsync(server, fileBytes: null, deletedAtUtc: DateTime.UtcNow);
        var deleting = await AddAssetAsync(server, TestImages.Jpeg(40, 30), deletedAtUtc: DateTime.UtcNow);
        await TrashTests.MarkForPurgeAsync(server, deleting);
        var unknown = Guid.NewGuid();
        var alsoGood = await AddAssetAsync(server, TestImages.Jpeg(40, 30), deletedAtUtc: DateTime.UtcNow);

        var answer = await RestoreOkAsync(server, token, [good, fileGone, deleting, unknown, alsoGood]);

        Assert.Equal([good, alsoGood], answer.Restored); // the bad ones did not stop them
        Assert.Equal(
            [new(fileGone, "FileMissing"), new(deleting, "DeletingForever"), new(unknown, "NotFound")],
            answer.NotRestored);
        Assert.Equal(new HashSet<Guid> { fileGone, deleting }, (await InTrashAsync(server)).ToHashSet());
    }

    [Theory]
    [InlineData(false)] // "delete forever" has only begun
    [InlineData(true)] // it is even finished: the row is gone
    public async Task RestoreMany_DuringDeleteForever_NeverBringsBackAHalfDeletedPhoto(bool finished)
    {
        // The worst moment: after the server looked at the items, and right before it changes them.
        var hook = new BeforeTheFirstWrite();
        await using var server = new ApiTestServer(configureServices: services =>
            services.ConfigureDbContext<PhotoLibraryDbContext>(options => options.AddInterceptors(hook)));
        await server.SetupAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var good = await AddAssetAsync(server, TestImages.Jpeg(40, 30), deletedAtUtc: DateTime.UtcNow);
        var deleting = await AddAssetAsync(server, TestImages.Jpeg(40, 30), deletedAtUtc: DateTime.UtcNow);
        var owner = await MemberIdAsync(server);
        hook.RunOnce(() => DeleteForeverAsync(server, owner, deleting, finished));

        var answer = await RestoreOkAsync(server, token, [good, deleting]);

        Assert.True(hook.HasRun);
        Assert.Equal([good], answer.Restored);
        Assert.Equal([new(deleting, "DeletingForever")], answer.NotRestored);
        Assert.Equal(finished ? [] : [deleting], await InTrashAsync(server));
    }

    [Theory]
    [InlineData(false)] // "delete forever" has only begun
    [InlineData(true)] // it is even finished: the row is gone
    public async Task RestoreOne_DuringDeleteForever_NeverSaysRestored(bool finished)
    {
        // The same worst moment for the older request that restores one item.
        var hook = new BeforeTheFirstWrite();
        await using var server = new ApiTestServer(configureServices: services =>
            services.ConfigureDbContext<PhotoLibraryDbContext>(options => options.AddInterceptors(hook)));
        await server.SetupAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var id = await AddAssetAsync(server, TestImages.Jpeg(40, 30), deletedAtUtc: DateTime.UtcNow);
        var owner = await MemberIdAsync(server);
        hook.RunOnce(() => DeleteForeverAsync(server, owner, id, finished));

        var response = await PostAsync(server, $"/api/v1/assets/{id}/restore", token, new StringContent(""));

        Assert.True(hook.HasRun);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode); // "is being deleted forever"
        Assert.Equal(finished ? [] : [id], await InTrashAsync(server));
    }

    [Fact]
    public async Task RestoreMany_WakesTheThumbnailJob()
    {
        // The real background job runs. Its own timer waits 10 minutes, so only the restore can wake it in time.
        await using var server = await StartAsync(thumbnailJob: true);
        var token = (await server.LoginOkAsync()).AccessToken;
        var id = await AddAssetAsync(server, TestImages.Jpeg(400, 300), deletedAtUtc: DateTime.UtcNow);

        await RestoreOkAsync(server, token, [id]);

        await WaitUntilAsync(
            async () => (await GetAssetAsync(server, id)).ThumbStatus == ThumbStatus.Ready,
            "the restored photo gets its thumbnails");
    }

    // ----- All or nothing, and the log -----

    [Fact]
    public async Task ErrorInTheMiddle_ChangesNothing()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var photos = new List<Guid>();
        var trashed = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            photos.Add(await AddAssetAsync(server, TestImages.Jpeg(40, 30)));
            trashed.Add(await AddAssetAsync(server, TestImages.Jpeg(40, 30), deletedAtUtc: DateTime.UtcNow));
        }

        // The database itself refuses the third change of one command, after two went well. FAIL (not ABORT) keeps the first
        // two in the open transaction, so only the transaction can take them back, like after a power cut.
        await server.WithDatabaseAsync((db, _) => db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE TestChanges (Id INTEGER);
            CREATE TRIGGER TestFail AFTER UPDATE ON Assets BEGIN
                INSERT INTO TestChanges VALUES (1);
                SELECT RAISE(FAIL, 'made-up error') WHERE (SELECT COUNT(*) FROM TestChanges) >= 3;
            END;
            """));

        await AssertFailsAsync(() => PostAsync(server, TrashPath, token, photos));
        Assert.Equal(trashed.ToHashSet(), (await InTrashAsync(server)).ToHashSet());

        await AssertFailsAsync(() => PostAsync(server, RestorePath, token, trashed));
        Assert.Equal(trashed.ToHashSet(), (await InTrashAsync(server)).ToHashSet());
    }

    [Fact]
    public async Task Log_HasOneLineWithTheNumber()
    {
        await using var server = await StartAsync();
        var token = (await server.LoginOkAsync()).AccessToken;
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            ids.Add(await AddAssetAsync(server, TestImages.Jpeg(40, 30)));
        }

        await TrashOkAsync(server, token, ids);
        await RestoreOkAsync(server, token, ids);

        var log = await server.ReadLogAsync();
        Assert.Single(log.Split('\n'), line => line.Contains("Moved 3 items to the trash in one request (3 asked)"));
        Assert.Single(log.Split('\n'), line => line.Contains("Restored 3 items from the trash in one request (3 asked)"));
        Assert.All(ids, id => Assert.DoesNotContain(id.ToString(), log, StringComparison.OrdinalIgnoreCase)); // no line per photo
    }

    // ----- Old and new versions together -----

    [Fact]
    public void AnswerOfAnOlderServer_HasNoLimit_SoTheAppKnowsItCannotSelectMany()
    {
        var old = JsonSerializer.Deserialize<TimelineBucketsResponse>("""{ "buckets": [] }""", JsonSerializerOptions.Web)!;

        Assert.Null(old.MaxAssetsPerChange);
    }

    // ----- Helpers -----

    private static async Task DeleteForeverAsync(ApiTestServer server, Guid owner, Guid id, bool finish)
    {
        var purger = server.Factory.Services.GetRequiredService<TrashPurger>();
        Assert.True(await purger.MarkOneAsync(owner, id, CancellationToken.None));
        if (finish)
        {
            Assert.True(await purger.TryFinishNowAsync(id, CancellationToken.None));
        }
    }

    private static Dictionary<string, string?> Limit(int items) => new() { ["MaxAssetsPerChange"] = items.ToString() };

    /// <summary>Rows without files (quick to make): enough for the trash, not for a restore.</summary>
    private static async Task<List<Guid>> AddManyAsync(ApiTestServer server, int count)
    {
        var owner = await MemberIdAsync(server);
        return await server.WithDatabaseAsync(async (db, _) =>
        {
            var assets = Enumerable.Range(1, count).Select(i => new Asset
            {
                Id = Guid.NewGuid(),
                OwnerId = owner,
                Sha256 = Hash(i),
                OriginalFileName = $"IMG_{i}.jpg",
                RelativePath = $"library/member/2026/12/{i}.jpg",
                Type = AssetType.Photo,
                MimeType = "image/jpeg",
                SizeBytes = 1234,
                TakenAtUtc = December,
                TakenAtLocal = December,
                TakenAtSource = DateSource.UploadTime,
                ThumbStatus = ThumbStatus.Pending,
                UploadedAtUtc = December,
            }).ToList();
            db.Assets.AddRange(assets);
            await db.SaveChangesAsync();
            return assets.Select(a => a.Id).ToList();
        });
    }

    private static async Task<TrashManyResponse> TrashOkAsync(ApiTestServer server, string token, IEnumerable<Guid> ids)
    {
        var response = await PostAsync(server, TrashPath, token, ids);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TrashManyResponse>())!;
    }

    private static async Task<RestoreManyResponse> RestoreOkAsync(ApiTestServer server, string token, IEnumerable<Guid> ids)
    {
        var response = await PostAsync(server, RestorePath, token, ids);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RestoreManyResponse>())!;
    }

    private static Task<HttpResponseMessage> PostAsync(ApiTestServer server, string path, string? token, IEnumerable<Guid> ids) =>
        PostAsync(server, path, token, JsonContent.Create(new AssetIdsRequest { Ids = [.. ids] }));

    private static Task<HttpResponseMessage> PostAsync(ApiTestServer server, string path, string? token, HttpContent content)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return server.Client.SendAsync(request);
    }

    private static async Task AssertFailsAsync(Func<Task<HttpResponseMessage>> send) =>
        Assert.Equal(HttpStatusCode.InternalServerError, (await send()).StatusCode);

    private static async Task<TimelineBucketsResponse> BucketsAsync(ApiTestServer server, string token) =>
        (await (await server.GetAsync("/api/v1/timeline/buckets", token)).Content.ReadFromJsonAsync<TimelineBucketsResponse>())!;

    private static Task<List<Guid>> InTrashAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((db, _) => db.Assets.Where(a => a.DeletedAtUtc != null).Select(a => a.Id).ToListAsync());

    private static Task<Guid> MemberIdAsync(ApiTestServer server) => server.GetUserIdAsync(ApiTestServer.MemberName);

    /// <summary>A made-up SHA-256 hash; a different number gives a different hash.</summary>
    private static string Hash(int number) => number.ToString("x").PadLeft(64, '0');

    /// <summary>
    /// Runs something once, right before the server's next write: when it begins a transaction, or at an UPDATE without one.
    /// By then the server has looked at the rows and at the files.
    /// </summary>
    private sealed class BeforeTheFirstWrite : IDbTransactionInterceptor, IDbCommandInterceptor
    {
        private Func<Task>? _action;

        public bool HasRun { get; private set; }

        public void RunOnce(Func<Task> action) => _action = action;

        public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            await RunAsync();
            return result;
        }

        public async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await RunAsync();
            return result;
        }

        private async Task RunAsync()
        {
            if (Interlocked.Exchange(ref _action, null) is { } action)
            {
                await action();
                HasRun = true;
            }
        }
    }
}
