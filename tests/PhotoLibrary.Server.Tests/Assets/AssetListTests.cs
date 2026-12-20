using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Assets;

public sealed class AssetListTests
{
    private static readonly DateTime December = new(2026, 12, 10, 12, 0, 0);

    /// <summary>Small pages, so a few photos already make several pages.</summary>
    private static ApiTestServer ServerWithPageSize(int pageSize) =>
        new(extraSettings: new Dictionary<string, string?> { ["AssetPageSize"] = pageSize.ToString() });

    [Fact]
    public async Task List_without_a_token_returns_401()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync("/api/v1/assets?month=2026-12", accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Only_photos_of_that_month_are_listed()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var adminId = await MemberIdAsync(server);
        await server.AddAssetAsync(adminId, Hash(1), takenAtLocal: new DateTime(2026, 11, 30, 23, 59, 59)); // November
        var first = await server.AddAssetAsync(adminId, Hash(2), takenAtLocal: new DateTime(2026, 12, 1, 0, 0, 0));
        var last = await server.AddAssetAsync(adminId, Hash(3), takenAtLocal: new DateTime(2026, 12, 31, 23, 59, 59));
        await server.AddAssetAsync(adminId, Hash(4), takenAtLocal: new DateTime(2027, 1, 1, 0, 0, 0)); // January

        var page = await GetPageOkAsync(server, tokens.AccessToken, "2026-12");

        Assert.Equal([last, first], page.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task Newest_photo_comes_first()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var adminId = await MemberIdAsync(server);
        var middle = await server.AddAssetAsync(adminId, Hash(1), takenAtLocal: December);
        var oldest = await server.AddAssetAsync(adminId, Hash(2), takenAtLocal: December.AddHours(-1));
        var newest = await server.AddAssetAsync(adminId, Hash(3), takenAtLocal: December.AddHours(1));

        var page = await GetPageOkAsync(server, tokens.AccessToken, "2026-12");

        Assert.Equal([newest, middle, oldest], page.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task Pages_follow_each_other_without_gaps_or_repeats()
    {
        await using var server = ServerWithPageSize(2);
        var tokens = await server.SetupAndLoginAsync();
        var adminId = await MemberIdAsync(server);
        var newestFirst = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            newestFirst.Insert(0, await server.AddAssetAsync(adminId, Hash(i), takenAtLocal: December.AddMinutes(i)));
        }

        var pages = await GetAllPagesAsync(server, tokens.AccessToken, "2026-12");

        Assert.Equal([2, 2, 1], pages.Select(p => p.Items.Count));
        Assert.Equal(newestFirst, pages.SelectMany(p => p.Items).Select(i => i.Id));
    }

    [Fact]
    public async Task Photos_with_the_same_time_are_not_lost_between_pages()
    {
        // Burst shots: 7 photos with exactly the same time. Only the id can tell them apart,
        // so the cursor must use the id too, or photos would be skipped or repeated.
        await using var server = ServerWithPageSize(2);
        var tokens = await server.SetupAndLoginAsync();
        var adminId = await MemberIdAsync(server);
        var added = new List<Guid>();
        for (var i = 0; i < 7; i++)
        {
            added.Add(await server.AddAssetAsync(adminId, Hash(i), takenAtLocal: December));
        }

        var pages = await GetAllPagesAsync(server, tokens.AccessToken, "2026-12");
        var listed = pages.SelectMany(p => p.Items).Select(i => i.Id).ToList();

        Assert.Equal([2, 2, 2, 1], pages.Select(p => p.Items.Count));
        Assert.Equal(7, listed.Distinct().Count()); // no photo twice
        Assert.Equal(added.Order(), listed.Order()); // and no photo missing
    }

    [Fact]
    public async Task Last_page_has_no_next_cursor()
    {
        await using var server = ServerWithPageSize(2);
        var tokens = await server.SetupAndLoginAsync();
        var adminId = await MemberIdAsync(server);
        await server.AddAssetAsync(adminId, Hash(1), takenAtLocal: December);
        await server.AddAssetAsync(adminId, Hash(2), takenAtLocal: December.AddMinutes(1));

        // Exactly one full page: there is nothing after it, so no cursor.
        var page = await GetPageOkAsync(server, tokens.AccessToken, "2026-12");

        Assert.Equal(2, page.Items.Count);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task Month_without_photos_gives_an_empty_page()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();

        var page = await GetPageOkAsync(server, tokens.AccessToken, "2026-12");

        Assert.Empty(page.Items);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task Photos_in_the_trash_are_not_listed()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var adminId = await MemberIdAsync(server);
        var kept = await server.AddAssetAsync(adminId, Hash(1), takenAtLocal: December);
        await server.AddAssetAsync(adminId, Hash(2), takenAtLocal: December, inTrash: true);

        var page = await GetPageOkAsync(server, tokens.AccessToken, "2026-12");

        Assert.Equal([kept], page.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task Photos_of_another_user_are_not_listed()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var otherUserId = await server.CreateUserAsync("other");
        await server.AddAssetAsync(otherUserId, Hash(1), takenAtLocal: December);

        var page = await GetPageOkAsync(server, tokens.AccessToken, "2026-12");

        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task Item_has_the_photo_details()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var id = await server.AddAssetAsync(
            await MemberIdAsync(server), Hash(1), sizeBytes: 5000,
            takenAtLocal: new DateTime(2026, 12, 10, 17, 30, 0),
            takenAtUtc: new DateTime(2026, 12, 10, 12, 0, 0),
            type: AssetType.Video);

        var item = Assert.Single((await GetPageOkAsync(server, tokens.AccessToken, "2026-12")).Items);

        Assert.Equal(id, item.Id);
        Assert.Equal("Video", item.Type);
        Assert.Equal("video/mp4", item.MimeType);
        Assert.Equal("VID_0001.mp4", item.OriginalFileName);
        Assert.Equal(5000, item.SizeBytes);
        Assert.Equal("Pending", item.ThumbStatus);
        Assert.Equal(new DateTime(2026, 12, 10, 17, 30, 0), item.TakenAtLocal);
        Assert.Equal(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc), item.TakenAtUtc);
        Assert.Equal(DateTimeKind.Utc, item.TakenAtUtc.Kind); // sent with a "Z", so clients know it is UTC
    }

    [Fact]
    public async Task Missing_month_returns_400()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();

        var response = await server.GetAsync("/api/v1/assets", tokens.AccessToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("month", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("2026-1")]
    [InlineData("december")]
    public async Task Bad_month_returns_400(string month)
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();

        var response = await server.GetAsync($"/api/v1/assets?month={Uri.EscapeDataString(month)}", tokens.AccessToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Bad_cursor_returns_400()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();

        var response = await server.GetAsync("/api/v1/assets?month=2026-12&cursor=hello", tokens.AccessToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("cursor", await response.Content.ReadAsStringAsync());
    }

    // ----- Helpers -----

    private static async Task<AssetPageResponse> GetPageOkAsync(
        ApiTestServer server, string accessToken, string month, string? cursor = null)
    {
        var path = $"/api/v1/assets?month={month}";
        if (cursor is not null)
        {
            path += $"&cursor={Uri.EscapeDataString(cursor)}";
        }

        var response = await server.GetAsync(path, accessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AssetPageResponse>())!;
    }

    /// <summary>Asks for page after page, the way the grid does while you scroll, until there is no next cursor.</summary>
    private static async Task<List<AssetPageResponse>> GetAllPagesAsync(ApiTestServer server, string accessToken, string month)
    {
        var pages = new List<AssetPageResponse>();
        string? cursor = null;
        do
        {
            var page = await GetPageOkAsync(server, accessToken, month, cursor);
            pages.Add(page);
            cursor = page.NextCursor;
            Assert.True(pages.Count < 20, "Too many pages: the cursor does not move forward.");
        }
        while (cursor is not null);

        return pages;
    }

    private static Task<Guid> MemberIdAsync(ApiTestServer server) => server.GetUserIdAsync(ApiTestServer.MemberName);

    /// <summary>A made-up SHA-256 hash; a different number gives a different hash.</summary>
    private static string Hash(int number) => number.ToString("x").PadLeft(64, '0');
}
