using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Assets;

/// <summary>The signed links in the asset list (task 2.1c). The links themselves are opened in SignedFileTests.</summary>
public sealed class AssetLinkTests
{
    private static readonly DateTime December = new(2026, 12, 10, 12, 0, 0);
    private static readonly TimeSpan SevenDays = TimeSpan.FromDays(7);   // Auth:ThumbnailUrlHours = 168
    private static readonly TimeSpan SixHours = TimeSpan.FromHours(6);   // Auth:OriginalUrlHours = 6
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task Ready_photo_has_small_preview_and_original_links()
    {
        await using var server = await StartAsync();
        var id = await AddReadyPhotoAsync(server, thumbVersion: 1);

        var urls = (await GetItemAsync(server)).Urls;

        Assert.StartsWith($"/api/v1/files/{id:N}/small?", urls.Small);
        Assert.StartsWith($"/api/v1/files/{id:N}/preview?", urls.Preview);
        Assert.StartsWith($"/api/v1/files/{id:N}/original?", urls.Original);
        Assert.All([urls.Small!, urls.Preview!, urls.Original], link => Assert.NotEmpty(Query(link)["sig"]));
    }

    [Fact]
    public async Task Pending_photo_has_only_an_original_link()
    {
        await using var server = await StartAsync();
        await server.AddAssetAsync(await MemberIdAsync(server), Hash(1), takenAtLocal: December); // Pending

        var urls = (await GetItemAsync(server)).Urls;

        Assert.Null(urls.Small);
        Assert.Null(urls.Preview);
        Assert.NotNull(urls.Original);
    }

    [Fact]
    public async Task Thumbnail_links_have_the_thumb_version()
    {
        await using var server = await StartAsync();
        await AddReadyPhotoAsync(server, thumbVersion: 3);

        var urls = (await GetItemAsync(server)).Urls;

        Assert.Equal("3", Query(urls.Small!)["v"]);
        Assert.Equal("3", Query(urls.Preview!)["v"]);
        Assert.False(Query(urls.Original).ContainsKey("v")); // an original has no thumbnail version
    }

    [Fact]
    public async Task Links_have_the_owner_id()
    {
        await using var server = await StartAsync();
        await AddReadyPhotoAsync(server, thumbVersion: 1);
        var adminId = await MemberIdAsync(server);

        var urls = (await GetItemAsync(server)).Urls;

        Assert.All([urls.Small!, urls.Preview!, urls.Original], link => Assert.Equal(adminId.ToString("N"), Query(link)["u"]));
    }

    [Fact]
    public async Task Thumbnail_links_stay_the_same_for_7_days()
    {
        await using var server = await StartAsync();
        await AddReadyPhotoAsync(server, thumbVersion: 1);
        MoveClockToStartOfNextBlock(server, SevenDays);
        var first = (await GetItemAsync(server)).Urls;

        server.Clock.Advance(SevenDays - OneSecond); // the last second of the same 7-day block
        var later = (await GetItemAsync(server)).Urls;

        // The same links, so the browser can use the thumbnails it already has.
        Assert.Equal(first.Small, later.Small);
        Assert.Equal(first.Preview, later.Preview);
    }

    [Fact]
    public async Task Thumbnail_links_change_in_the_next_7_day_block()
    {
        await using var server = await StartAsync();
        await AddReadyPhotoAsync(server, thumbVersion: 1);
        MoveClockToStartOfNextBlock(server, SevenDays);
        var first = (await GetItemAsync(server)).Urls;

        server.Clock.Advance(SevenDays);
        var next = (await GetItemAsync(server)).Urls;

        Assert.NotEqual(first.Small, next.Small);
        Assert.NotEqual(first.Preview, next.Preview);
    }

    [Fact]
    public async Task Original_link_stays_the_same_for_6_hours_then_changes()
    {
        await using var server = await StartAsync();
        await AddReadyPhotoAsync(server, thumbVersion: 1);
        MoveClockToStartOfNextBlock(server, SevenDays); // also the start of a 6-hour block (7 days = 28 × 6 hours)
        var first = (await GetItemAsync(server)).Urls.Original;

        server.Clock.Advance(SixHours - OneSecond);
        var sameBlock = (await GetItemAsync(server)).Urls.Original;
        server.Clock.Advance(OneSecond);
        var nextBlock = (await GetItemAsync(server)).Urls.Original;

        Assert.Equal(first, sameBlock);
        Assert.NotEqual(first, nextBlock);
    }

    [Fact]
    public async Task Each_link_expires_at_the_end_of_the_next_block()
    {
        await using var server = await StartAsync();
        await AddReadyPhotoAsync(server, thumbVersion: 1);
        var blockStart = MoveClockToStartOfNextBlock(server, SevenDays);

        var urls = (await GetItemAsync(server)).Urls;

        // Made at the very start of a block, so the link works for two whole blocks.
        Assert.Equal(blockStart + 2 * SevenDays, Expiry(urls.Small!));
        Assert.Equal(blockStart + 2 * SevenDays, Expiry(urls.Preview!));
        Assert.Equal(blockStart + 2 * SixHours, Expiry(urls.Original));
    }

    // ----- Helpers -----

    /// <summary>A server where setup has run (the admin exists). Each request logs in again: see <see cref="GetItemAsync"/>.</summary>
    private static async Task<ApiTestServer> StartAsync()
    {
        var server = new ApiTestServer();
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync()).StatusCode);
        return server;
    }

    /// <summary>
    /// Lists December 2026 and returns its only photo. Logs in first, because the tests move the clock by
    /// days, and an access token works for only 15 minutes.
    /// </summary>
    private static async Task<AssetSummary> GetItemAsync(ApiTestServer server)
    {
        var token = (await server.LoginOkAsync()).AccessToken;
        var response = await server.GetAsync("/api/v1/assets?month=2026-12", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = (await response.Content.ReadFromJsonAsync<AssetPageResponse>())!;
        return Assert.Single(page.Items);
    }

    private static async Task<Guid> AddReadyPhotoAsync(ApiTestServer server, int thumbVersion)
    {
        var id = await server.AddAssetAsync(await MemberIdAsync(server), Hash(1), takenAtLocal: December);
        await server.WithDatabaseAsync(async (db, _) =>
        {
            var asset = (await db.Assets.FindAsync(id))!;
            asset.ThumbStatus = ThumbStatus.Ready;
            asset.ThumbVersion = thumbVersion;
            return await db.SaveChangesAsync();
        });
        return id;
    }

    /// <summary>
    /// Moves the fake clock forward to where the next block of <paramref name="block"/> starts
    /// (blocks are counted from 1970-01-01, like the server does). Returns that moment.
    /// </summary>
    private static DateTimeOffset MoveClockToStartOfNextBlock(ApiTestServer server, TimeSpan block)
    {
        var blockSeconds = (long)block.TotalSeconds;
        var now = server.Clock.GetUtcNow().ToUnixTimeSeconds();
        var nextStart = DateTimeOffset.FromUnixTimeSeconds((now / blockSeconds + 1) * blockSeconds);
        server.Clock.SetUtcNow(nextStart);
        return nextStart;
    }

    /// <summary>The "exp" of a link as a time.</summary>
    private static DateTimeOffset Expiry(string link) => DateTimeOffset.FromUnixTimeSeconds(long.Parse(Query(link)["exp"]));

    /// <summary>The query part of a link ("?u=..&amp;exp=..") as name → value.</summary>
    private static Dictionary<string, string> Query(string link) =>
        link[(link.IndexOf('?') + 1)..]
            .Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => parts[1]);

    private static Task<Guid> MemberIdAsync(ApiTestServer server) => server.GetUserIdAsync(ApiTestServer.MemberName);

    private static string Hash(int number) => number.ToString("x").PadLeft(64, '0');
}
