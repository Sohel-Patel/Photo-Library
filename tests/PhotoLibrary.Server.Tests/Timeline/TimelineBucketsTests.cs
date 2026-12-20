using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Timeline;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Timeline;

public sealed class TimelineBucketsTests
{
    private const string BucketsPath = "/api/v1/timeline/buckets";

    [Fact]
    public async Task Buckets_without_a_token_returns_401()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync(BucketsPath, accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Empty_library_has_no_buckets()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();

        var buckets = await GetBucketsOkAsync(server, tokens.AccessToken);

        Assert.Empty(buckets);
    }

    [Fact]
    public async Task Photos_are_counted_per_month_newest_first()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var adminId = await MemberIdAsync(server);
        await server.AddAssetAsync(adminId, Hash(1), takenAtLocal: new DateTime(2025, 12, 24, 18, 0, 0));
        await server.AddAssetAsync(adminId, Hash(2), takenAtLocal: new DateTime(2026, 3, 1, 9, 0, 0));
        await server.AddAssetAsync(adminId, Hash(3), takenAtLocal: new DateTime(2026, 12, 1, 0, 0, 0));
        await server.AddAssetAsync(adminId, Hash(4), takenAtLocal: new DateTime(2026, 12, 31, 23, 59, 59));

        var buckets = await GetBucketsOkAsync(server, tokens.AccessToken);

        // 2026 before 2025: the year counts first, then the month.
        Assert.Equal(
            [new("2026-12", 2), new("2026-03", 1), new("2025-12", 1)],
            buckets);
    }

    [Fact]
    public async Task Videos_are_counted_too()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var adminId = await MemberIdAsync(server);
        var december = new DateTime(2026, 12, 5, 12, 0, 0);
        await server.AddAssetAsync(adminId, Hash(1), takenAtLocal: december);
        await server.AddAssetAsync(adminId, Hash(2), takenAtLocal: december, type: AssetType.Video);

        var buckets = await GetBucketsOkAsync(server, tokens.AccessToken);

        Assert.Equal([new TimelineBucket("2026-12", 2)], buckets);
    }

    [Fact]
    public async Task Photos_in_the_trash_are_not_counted()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var adminId = await MemberIdAsync(server);
        var december = new DateTime(2026, 12, 5, 12, 0, 0);
        var march = new DateTime(2026, 3, 5, 12, 0, 0);
        await server.AddAssetAsync(adminId, Hash(1), takenAtLocal: december);
        await server.AddAssetAsync(adminId, Hash(2), takenAtLocal: december, inTrash: true);
        await server.AddAssetAsync(adminId, Hash(3), takenAtLocal: march, inTrash: true); // March has only a trashed photo

        var buckets = await GetBucketsOkAsync(server, tokens.AccessToken);

        Assert.Equal([new TimelineBucket("2026-12", 1)], buckets);
    }

    [Fact]
    public async Task Photos_of_another_user_are_not_counted()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var otherUserId = await server.CreateUserAsync("other");
        await server.AddAssetAsync(otherUserId, Hash(1), takenAtLocal: new DateTime(2026, 12, 5, 12, 0, 0));

        var buckets = await GetBucketsOkAsync(server, tokens.AccessToken);

        Assert.Empty(buckets);
    }

    [Fact]
    public async Task Month_comes_from_the_local_time_not_UTC()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        // Taken at 03:00 on 1 January in India (UTC+5:30). In UTC it was still 31 December.
        await server.AddAssetAsync(
            await MemberIdAsync(server),
            Hash(1),
            takenAtLocal: new DateTime(2027, 1, 1, 3, 0, 0),
            takenAtUtc: new DateTime(2026, 12, 31, 21, 30, 0));

        var buckets = await GetBucketsOkAsync(server, tokens.AccessToken);

        Assert.Equal([new TimelineBucket("2027-01", 1)], buckets);
    }

    // ----- Helpers -----

    private static async Task<IReadOnlyList<TimelineBucket>> GetBucketsOkAsync(ApiTestServer server, string accessToken)
    {
        var response = await server.GetAsync(BucketsPath, accessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TimelineBucketsResponse>())!.Buckets;
    }

    private static Task<Guid> MemberIdAsync(ApiTestServer server) => server.GetUserIdAsync(ApiTestServer.MemberName);

    /// <summary>A made-up SHA-256 hash; a different number gives a different hash.</summary>
    private static string Hash(int number) => number.ToString("x").PadLeft(64, '0');
}
