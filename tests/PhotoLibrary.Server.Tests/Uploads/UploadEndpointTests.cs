using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Uploads;

namespace PhotoLibrary.Server.Tests.Uploads;

public sealed class UploadEndpointTests
{
    private const long Gb = 1024L * 1024 * 1024;

    // 300 KB of random bytes. Step 5b does not look inside the file yet, so it does not need to be a photo.
    private static readonly byte[] File300Kb = RandomNumberGenerator.GetBytes(300 * 1024);

    [Fact]
    public async Task Upload_without_login_is_refused()
    {
        await using var server = new ApiTestServer();
        var tus = new TusTestClient(server.Client, accessToken: null);

        var response = await tus.CreateForAsync(File300Kb);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Upload_start_is_accepted_and_gets_its_own_url()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);

        var response = await tus.CreateForAsync(File300Kb);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        Assert.StartsWith(TusTestClient.UploadsUrl + "/", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Upload_id_contains_the_owner_and_file_is_in_uploads_tmp()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);

        var uploadUrl = await CreateOkAsync(tus, File300Kb);

        var uploadId = uploadUrl.ToString().Split('/').Last();
        Assert.True(UploadFileId.TryGetOwner(uploadId, out var ownerId));
        Assert.Equal(await server.GetUserIdAsync(ApiTestServer.MemberName), ownerId);
        Assert.True(File.Exists(Path.Combine(server.StorageRoot, "uploads", "tmp", uploadId)));
    }

    [Fact]
    public async Task Whole_file_can_be_sent_in_one_piece()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var uploadUrl = await CreateOkAsync(tus, File300Kb);

        var response = await tus.PatchAsync(uploadUrl, offset: 0, File300Kb);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(File300Kb.Length, TusTestClient.GetOffset(response));
    }

    [Fact]
    public async Task Interrupted_upload_can_continue_from_last_byte()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var uploadUrl = await CreateOkAsync(tus, File300Kb);

        // The phone sends the first 100 KB, then the connection breaks.
        var firstPart = File300Kb[..(100 * 1024)];
        Assert.Equal(HttpStatusCode.NoContent, (await tus.PatchAsync(uploadUrl, 0, firstPart)).StatusCode);

        // Later the phone asks how much the server has, and sends the rest from there.
        var head = await tus.HeadAsync(uploadUrl);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        var offset = TusTestClient.GetOffset(head);
        Assert.Equal(firstPart.Length, offset);

        var rest = await tus.PatchAsync(uploadUrl, offset, File300Kb[(int)offset..]);

        Assert.Equal(HttpStatusCode.NoContent, rest.StatusCode);
        Assert.Equal(File300Kb.Length, TusTestClient.GetOffset(rest));
    }

    [Fact]
    public async Task Other_users_upload_cannot_be_continued_or_seen()
    {
        await using var server = new ApiTestServer();
        var adminTus = await LoggedInTusAsync(server);
        var uploadUrl = await CreateOkAsync(adminTus, File300Kb);

        await server.CreateUserAsync("other", "other long password");
        var otherLogin = await server.LoginAsync("other", "other long password");
        var otherTokens = (await otherLogin.Content.ReadFromJsonAsync<TokenResponse>())!;
        var otherTus = new TusTestClient(server.Client, otherTokens.AccessToken);

        Assert.Equal(HttpStatusCode.NotFound, (await otherTus.HeadAsync(uploadUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherTus.PatchAsync(uploadUrl, 0, File300Kb)).StatusCode);

        // Nothing was written by the other user.
        Assert.Equal(0, TusTestClient.GetOffset(await adminTus.HeadAsync(uploadUrl)));
    }

    [Theory]
    [InlineData("../../library/x")]
    [InlineData("not-a-real-id")]
    public async Task Made_up_upload_id_is_not_found(string uploadId)
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);

        var response = await tus.HeadAsync(new Uri($"{TusTestClient.UploadsUrl}/{uploadId}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Known_hash_upload_is_refused_before_sending()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var metadata = TusTestClient.MetadataFor(File300Kb);
        await server.AddAssetAsync(await server.GetUserIdAsync(ApiTestServer.MemberName), metadata["sha256"]);

        var response = await tus.CreateAsync(File300Kb.Length, metadata);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("already have", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("filename")]
    [InlineData("sha256")]
    public async Task Upload_without_file_name_or_hash_is_refused(string missingKey)
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var metadata = TusTestClient.MetadataFor(File300Kb);
        metadata.Remove(missingKey);

        var response = await tus.CreateAsync(File300Kb.Length, metadata);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(missingKey, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("sha256", "not-a-hash")]
    [InlineData("lastModified", "yesterday")]
    public async Task Upload_with_bad_metadata_is_refused(string key, string badValue)
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var metadata = TusTestClient.MetadataFor(File300Kb);
        metadata[key] = badValue;

        var response = await tus.CreateAsync(File300Kb.Length, metadata);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(key, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Empty_file_is_refused()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);

        var response = await tus.CreateAsync(0, TusTestClient.MetadataFor([]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task File_too_big_is_refused()
    {
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?>
        {
            ["MaxUploadSizeMb"] = "1",
        });
        var tus = await LoggedInTusAsync(server);

        var response = await tus.CreateAsync(2 * 1024 * 1024, TusTestClient.MetadataFor(File300Kb));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task User_quota_full_upload_is_refused()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var adminId = await server.GetUserIdAsync(ApiTestServer.MemberName);
        await server.SetQuotaAsync(adminId, quotaBytes: 200 * 1024); // 200 KB, the file is 300 KB

        var response = await tus.CreateForAsync(File300Kb);

        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
        Assert.Contains("Your storage is full", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Server_limit_reached_upload_is_refused()
    {
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?>
        {
            ["MaxStorageGb"] = "1",
        });
        var tus = await LoggedInTusAsync(server);
        var otherUserId = await server.CreateUserAsync("other");
        await server.AddAssetAsync(otherUserId, new string('a', 64), sizeBytes: Gb); // the other user filled the server

        var response = await tus.CreateForAsync(File300Kb);

        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
        Assert.Contains("server is full", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Disk_almost_full_upload_is_refused()
    {
        await using var server = new ApiTestServer(
            extraSettings: new Dictionary<string, string?> { ["MinFreeSpaceGb"] = "5" },
            configureServices: services => services.Replace(
                ServiceDescriptor.Singleton<IDiskSpace>(new FakeDiskSpace(freeBytes: 5 * Gb + 100 * 1024))));
        var tus = await LoggedInTusAsync(server);

        var response = await tus.CreateForAsync(File300Kb);

        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
        Assert.Contains("almost full", await response.Content.ReadAsStringAsync());
    }

    // ----- Helpers -----

    private static async Task<TusTestClient> LoggedInTusAsync(ApiTestServer server)
    {
        var tokens = await server.SetupAndLoginAsync();
        return new TusTestClient(server.Client, tokens.AccessToken);
    }

    private static async Task<Uri> CreateOkAsync(TusTestClient tus, byte[] file)
    {
        var response = await tus.CreateForAsync(file);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return response.Headers.Location!;
    }

    /// <summary>A disk that always has the same free space.</summary>
    private sealed class FakeDiskSpace(long freeBytes) : IDiskSpace
    {
        public long GetFreeBytes(string path) => freeBytes;
    }
}
