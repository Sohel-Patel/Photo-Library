using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Core.Thumbnails;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Thumbnails;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Assets;

/// <summary>Thumbnail and original download (step 7c).</summary>
public sealed class AssetFileTests
{
    // ----- Thumbnails -----

    [Fact]
    public async Task Thumbnail_without_a_token_returns_401()
    {
        await using var server = await StartAsync();
        var id = await AddReadyPhotoAsync(server);

        var response = await server.GetAsync($"/api/v1/assets/{id}/thumbnail", accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Ready_photo_gives_a_small_webp_thumbnail()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddReadyPhotoAsync(server);

        var response = await server.GetAsync($"/api/v1/assets/{id}/thumbnail", token); // no size = small

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/webp", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            await File.ReadAllBytesAsync(ThumbnailPath(server, id, ThumbnailSize.Small)),
            await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Preview_size_gives_the_preview_file()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddReadyPhotoAsync(server);

        var response = await server.GetAsync($"/api/v1/assets/{id}/thumbnail?size=preview", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            await File.ReadAllBytesAsync(ThumbnailPath(server, id, ThumbnailSize.Preview)),
            await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Thumbnail_has_long_cache_header()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddReadyPhotoAsync(server);

        var response = await server.GetAsync($"/api/v1/assets/{id}/thumbnail", token);

        var cache = response.Headers.CacheControl!;
        Assert.True(cache.Private);
        Assert.Equal(TimeSpan.FromSeconds(31536000), cache.MaxAge); // one year
        Assert.Contains(cache.Extensions, e => e.Name == "immutable");
    }

    [Fact]
    public async Task Unknown_size_returns_400()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddReadyPhotoAsync(server);

        var response = await server.GetAsync($"/api/v1/assets/{id}/thumbnail?size=huge", token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Pending_photo_has_no_thumbnail_yet()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600)); // thumbnails not made yet

        var response = await server.GetAsync($"/api/v1/assets/{id}/thumbnail", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.CacheControl?.MaxAge); // a "not found" must not be kept by the browser
    }

    [Fact]
    public async Task Missing_thumbnail_file_is_queued_again()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddReadyPhotoAsync(server);
        File.Delete(ThumbnailPath(server, id, ThumbnailSize.Small)); // someone cleaned the thumbs folder

        var response = await server.GetAsync($"/api/v1/assets/{id}/thumbnail", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ThumbStatus.Pending, (await GetAssetAsync(server, id)).ThumbStatus); // back in the queue
        // The job's bell was rung: waiting for it ends at once, long before the 10-minute timer.
        var signal = server.Factory.Services.GetRequiredService<ThumbnailSignal>();
        await signal.WaitAsync(TimeSpan.FromMinutes(10), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Thumbnail_of_another_users_photo_returns_404()
    {
        await using var server = await StartAsync();
        var id = await AddReadyPhotoAsync(server); // the admin's photo
        await server.CreateUserAsync("other");
        var otherToken = await OtherUserTokenAsync(server);

        var response = await server.GetAsync($"/api/v1/assets/{id}/thumbnail", otherToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ----- Originals -----

    [Fact]
    public async Task Original_without_a_token_returns_401()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));

        var response = await server.GetAsync($"/api/v1/assets/{id}/original", accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Original_is_the_exact_uploaded_bytes()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var bytes = TestImages.Jpeg(800, 600);
        var id = await AddAssetAsync(server, bytes);

        var response = await server.GetAsync($"/api/v1/assets/{id}/original", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Original_has_the_original_file_name()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600), relativePath: "library/member/2026/12/Holiday photo.jpg");

        var response = await server.GetAsync($"/api/v1/assets/{id}/original", token);

        var disposition = response.Content.Headers.ContentDisposition!;
        Assert.Equal("attachment", disposition.DispositionType);
        Assert.Equal("Holiday photo.jpg", disposition.FileNameStar);
    }

    [Fact]
    public async Task Range_request_returns_only_that_part()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var bytes = TestImages.Jpeg(800, 600);
        var id = await AddAssetAsync(server, bytes);
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/assets/{id}/original");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Range = new RangeHeaderValue(100, 199); // bytes 100 to 199

        var response = await server.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode); // 206
        Assert.Equal(bytes[100..200], await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Original_of_a_photo_in_the_trash_can_still_be_downloaded()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));
        await server.WithDatabaseAsync(async (db, _) =>
        {
            (await db.Assets.FindAsync(id))!.DeletedAtUtc = DateTime.UtcNow;
            return await db.SaveChangesAsync();
        });

        var response = await server.GetAsync($"/api/v1/assets/{id}/original", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Original_of_another_users_photo_returns_404()
    {
        await using var server = await StartAsync();
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600)); // the admin's photo
        await server.CreateUserAsync("other");
        var otherToken = await OtherUserTokenAsync(server);

        var response = await server.GetAsync($"/api/v1/assets/{id}/original", otherToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Original_with_a_missing_file_returns_404()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await AddAssetAsync(server, fileBytes: null); // a row, but no file on disk

        var response = await server.GetAsync($"/api/v1/assets/{id}/original", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("thumbnail")]
    [InlineData("original")]
    public async Task Unknown_id_returns_404(string file)
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);

        var response = await server.GetAsync($"/api/v1/assets/{Guid.NewGuid()}/{file}", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ----- Helpers -----

    /// <summary>A photo with real thumbnails on disk and ThumbStatus Ready, made by the real thumbnail code.</summary>
    private static async Task<Guid> AddReadyPhotoAsync(ApiTestServer server)
    {
        var id = await AddAssetAsync(server, TestImages.Jpeg(800, 600));
        await server.WithDatabaseAsync((_, services) =>
            services.GetRequiredService<ThumbnailService>().ProcessBatchAsync(CancellationToken.None));
        Assert.Equal(ThumbStatus.Ready, (await GetAssetAsync(server, id)).ThumbStatus);
        return id;
    }

    private static async Task<string> TokenAsync(ApiTestServer server) => (await server.LoginOkAsync()).AccessToken;

    private static async Task<string> OtherUserTokenAsync(ApiTestServer server)
    {
        var response = await server.LoginAsync(userName: "other", password: "another long password");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken;
    }
}
