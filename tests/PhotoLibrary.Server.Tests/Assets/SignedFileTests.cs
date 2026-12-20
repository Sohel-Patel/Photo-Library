using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Server.Assets;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Thumbnails;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Assets;

/// <summary>Opening signed file links without a token (task 2.1d).</summary>
public sealed class SignedFileTests
{
    // ----- Links that work -----

    [Fact]
    public async Task Small_link_works_without_a_token()
    {
        await using var server = await StartAsync();
        var (id, urls) = await AddReadyPhotoAsync(server);

        var response = await server.GetAsync(urls.Small!, accessToken: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/webp", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            await File.ReadAllBytesAsync(ThumbnailPath(server, id, ThumbnailSize.Small)),
            await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Preview_link_gives_the_preview_file()
    {
        await using var server = await StartAsync();
        var (id, urls) = await AddReadyPhotoAsync(server);

        var response = await server.GetAsync(urls.Preview!, accessToken: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            await File.ReadAllBytesAsync(ThumbnailPath(server, id, ThumbnailSize.Preview)),
            await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Original_link_gives_the_exact_uploaded_bytes()
    {
        await using var server = await StartAsync();
        var bytes = TestImages.Jpeg(800, 600);
        var (_, urls) = await AddReadyPhotoAsync(server, bytes);

        var response = await server.GetAsync(urls.Original, accessToken: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
        Assert.NotNull(response.Content.Headers.ContentDisposition?.FileNameStar); // with its original file name
    }

    [Fact]
    public async Task Original_link_supports_range_requests()
    {
        await using var server = await StartAsync();
        var bytes = TestImages.Jpeg(800, 600);
        var (_, urls) = await AddReadyPhotoAsync(server, bytes);
        var request = new HttpRequestMessage(HttpMethod.Get, urls.Original);
        request.Headers.Range = new RangeHeaderValue(100, 199); // bytes 100 to 199, like a video jumping ahead

        var response = await server.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode); // 206
        Assert.Equal(bytes[100..200], await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Link_from_the_asset_list_works()
    {
        await using var server = await StartAsync();
        var (id, _) = await AddReadyPhotoAsync(server);
        var token = (await server.LoginOkAsync()).AccessToken;
        var list = await server.GetAsync($"/api/v1/assets?month={DateTime.UtcNow:yyyy-MM}", token);
        var item = Assert.Single((await list.Content.ReadFromJsonAsync<AssetPageResponse>())!.Items);

        var response = await server.GetAsync(item.Urls.Small!, accessToken: null); // no token, like an img tag

        Assert.Equal(id, item.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ----- Links that were changed: 403 -----

    [Fact]
    public async Task Link_without_a_signature_returns_403()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);
        var withoutSignature = urls.Small![..urls.Small!.IndexOf("&sig=", StringComparison.Ordinal)];

        var response = await server.GetAsync(withoutSignature, accessToken: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Link_with_a_changed_signature_returns_403()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);
        var link = urls.Small!;
        var lastChar = link[^1];
        var changed = link[..^1] + (lastChar == 'A' ? 'B' : 'A'); // one letter of the signature

        var response = await server.GetAsync(changed, accessToken: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Link_used_for_another_photo_returns_403()
    {
        await using var server = await StartAsync();
        var (first, urls) = await AddReadyPhotoAsync(server);
        var (second, _) = await AddReadyPhotoAsync(server);
        var otherPhoto = urls.Small!.Replace(first.ToString("N"), second.ToString("N"));

        var response = await server.GetAsync(otherPhoto, accessToken: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Small_link_cannot_download_the_original()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);
        var original = urls.Small!.Replace("/small?", "/original?");

        var response = await server.GetAsync(original, accessToken: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Link_with_a_changed_expiry_returns_403()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);
        var exp = Query(urls.Small!)["exp"];
        var longer = urls.Small!.Replace($"exp={exp}", $"exp={long.Parse(exp) + 86400}"); // one day more

        var response = await server.GetAsync(longer, accessToken: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_kind_returns_404()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);

        var response = await server.GetAsync(urls.Small!.Replace("/small?", "/huge?"), accessToken: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ----- Expiry -----

    [Fact]
    public async Task Thumbnail_link_works_for_at_least_7_days_and_at_most_14()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);

        server.Clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromSeconds(1));
        var after7Days = await server.GetAsync(urls.Small!, accessToken: null);
        server.Clock.Advance(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1)); // 14 days after it was made
        var after14Days = await server.GetAsync(urls.Small!, accessToken: null);

        Assert.Equal(HttpStatusCode.OK, after7Days.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, after14Days.StatusCode);
    }

    [Fact]
    public async Task Original_link_expires_after_6_to_12_hours()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);

        server.Clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1));
        var after6Hours = await server.GetAsync(urls.Original, accessToken: null);
        server.Clock.Advance(TimeSpan.FromHours(6) + TimeSpan.FromSeconds(1)); // 12 hours after it was made
        var after12Hours = await server.GetAsync(urls.Original, accessToken: null);

        Assert.Equal(HttpStatusCode.OK, after6Hours.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, after12Hours.StatusCode);
    }

    [Fact]
    public async Task Link_works_until_one_second_before_its_expiry()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);
        server.Clock.SetUtcNow(Expiry(urls.Small!) - TimeSpan.FromSeconds(1));

        var response = await server.GetAsync(urls.Small!, accessToken: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Expired_link_returns_403_and_is_not_cached()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);
        server.Clock.SetUtcNow(Expiry(urls.Small!));

        var response = await server.GetAsync(urls.Small!, accessToken: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(response.Headers.CacheControl?.MaxAge);
    }

    // ----- Owner check and files -----

    [Fact]
    public async Task Signed_link_for_another_users_photo_returns_404()
    {
        await using var server = await StartAsync();
        var (adminPhoto, _) = await AddReadyPhotoAsync(server);
        var otherUser = await server.CreateUserAsync("other");

        // A correctly signed link, but it says the photo belongs to "other". The owner check still says no.
        var link = Links(server).Build(new FileUrlClaim(
            FileUrlKind.Small, adminPhoto, otherUser, Version: 1, ExpiresAtUnix: server.Clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds()));
        var response = await server.GetAsync(link, accessToken: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Signed_link_for_a_pending_photo_returns_404()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600)); // no thumbnails yet
        var adminId = await server.GetUserIdAsync(ApiTestServer.MemberName);

        var link = Links(server).Build(new FileUrlClaim(
            FileUrlKind.Small, id, adminId, Version: 0, ExpiresAtUnix: server.Clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds()));
        var response = await server.GetAsync(link, accessToken: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Signed_thumbnail_is_cached_until_the_link_expires()
    {
        await using var server = await StartAsync();
        var (_, urls) = await AddReadyPhotoAsync(server);

        var response = await server.GetAsync(urls.Small!, accessToken: null);

        var cache = response.Headers.CacheControl!;
        Assert.True(cache.Private);
        Assert.Contains(cache.Extensions, e => e.Name == "immutable");
        var timeToExpiry = Expiry(urls.Small!) - server.Clock.GetUtcNow();
        Assert.NotNull(cache.MaxAge);
        Assert.InRange(cache.MaxAge.Value, timeToExpiry - TimeSpan.FromSeconds(1), timeToExpiry + TimeSpan.FromSeconds(1));
    }

    // ----- The log -----

    [Theory]
    [InlineData("Warning")]     // the normal setting
    [InlineData("Information")] // someone turns on more logging: ASP.NET then logs every request with its full URL
    [InlineData("Debug")]
    public async Task Signed_link_signature_is_not_written_to_the_log(string aspNetLogLevel)
    {
        await using var server = await StartAsync(new Dictionary<string, string?>
        {
            ["Serilog:MinimumLevel:Default"] = "Debug",
            ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore"] = aspNetLogLevel,
        });
        var (_, urls) = await AddReadyPhotoAsync(server);
        var signature = Query(urls.Small!)["sig"];

        Assert.Equal(HttpStatusCode.OK, (await server.GetAsync(urls.Small!, accessToken: null)).StatusCode);

        // The request line is written just after the answer. Wait for it, so we know the request was logged.
        await WaitUntilAsync(async () => (await server.ReadLogAsync()).Contains("/api/v1/files/"), "the request in the log");
        var log = await server.ReadLogAsync();
        Assert.DoesNotContain("sig=", log);
        Assert.DoesNotContain(signature, log);
        if (aspNetLogLevel != "Warning")
        {
            // The full URL was logged, but with the signature hidden.
            Assert.Contains("sig-hidden", log);
        }
    }

    // ----- Helpers -----

    /// <summary>A photo with real thumbnails (made by the real thumbnail code) and its signed links.</summary>
    private static async Task<(Guid Id, AssetUrls Urls)> AddReadyPhotoAsync(ApiTestServer server, byte[]? bytes = null)
    {
        var id = await AddAssetAsync(server, bytes ?? TestImages.Jpeg(800, 600));
        await server.WithDatabaseAsync((_, services) =>
            services.GetRequiredService<ThumbnailService>().ProcessBatchAsync(CancellationToken.None));
        var asset = await GetAssetAsync(server, id);
        Assert.Equal(ThumbStatus.Ready, asset.ThumbStatus);
        return (id, Links(server).ForAsset(asset.Id, asset.OwnerId, asset.ThumbStatus, asset.ThumbVersion));
    }

    private static FileUrlService Links(ApiTestServer server) => server.Factory.Services.GetRequiredService<FileUrlService>();

    private static DateTimeOffset Expiry(string link) => DateTimeOffset.FromUnixTimeSeconds(long.Parse(Query(link)["exp"]));

    private static Dictionary<string, string> Query(string link) =>
        link[(link.IndexOf('?') + 1)..]
            .Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => parts[1]);
}
