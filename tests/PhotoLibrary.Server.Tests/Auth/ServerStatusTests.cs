using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Server.Tests.Auth;

/// <summary>GET /api/v1/server/status: how much THIS user may still upload, and the upload limits.</summary>
public sealed class ServerStatusTests
{
    private const long Mb = 1024L * 1024;
    private const long Gb = 1024L * Mb;
    private const string StatusUrl = "/api/v1/server/status";

    [Fact]
    public async Task Status_WithoutLogin_Is401()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await server.GetAsync(StatusUrl, accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Status_ShowsRoomLimitedByDisk()
    {
        // 100 MB of the disk are free above the 5 GB that must stay free.
        await using var server = ServerWithDisk(freeBytes: 5 * Gb + 100 * Mb);

        var status = await GetStatusAsync(server);

        Assert.Equal(100 * Mb, status.RoomBytes);
        Assert.Equal("Disk", status.LimitedBy);
        Assert.True(status.UploadsAccepted);
        Assert.Null(status.Reason);
    }

    [Fact]
    public async Task Status_ShowsRoomLimitedByServerLimit()
    {
        await using var server = ServerWithDisk(freeBytes: 1000 * Gb, extraSettings: new() { ["MaxStorageGb"] = "1" });
        await server.SetupAsync();
        var otherUserId = await server.CreateUserAsync("other");
        await server.AddAssetAsync(otherUserId, new string('a', 64), sizeBytes: 300 * Mb); // another user's photo counts for the server

        var status = await GetStatusAsync(server, setUp: false);

        Assert.Equal(Gb - 300 * Mb, status.RoomBytes);
        Assert.Equal("ServerLimit", status.LimitedBy);
        Assert.True(status.UploadsAccepted);
    }

    [Fact]
    public async Task Status_ShowsRoomLimitedByYourQuota()
    {
        await using var server = ServerWithDisk(freeBytes: 1000 * Gb);
        await server.SetupAsync();
        var adminId = await server.GetUserIdAsync(ApiTestServer.MemberName);
        await server.SetQuotaAsync(adminId, quotaBytes: 10 * Mb);
        await server.AddAssetAsync(adminId, new string('a', 64), sizeBytes: 3 * Mb);

        var status = await GetStatusAsync(server, setUp: false);

        Assert.Equal(7 * Mb, status.RoomBytes);
        Assert.Equal("YourQuota", status.LimitedBy);
        Assert.Equal(3 * Mb, status.UserUsedBytes);
        Assert.Equal(10 * Mb, status.UserQuotaBytes);
    }

    [Fact]
    public async Task Status_DiskBelowMinFree_SaysUploadsNotAccepted_WithReason()
    {
        // 1 MB short of the 5 GB that must stay free.
        await using var server = ServerWithDisk(freeBytes: 5 * Gb - Mb);

        var status = await GetStatusAsync(server);

        Assert.Equal(0, status.RoomBytes);
        Assert.Equal("Disk", status.LimitedBy);
        Assert.False(status.UploadsAccepted);
        Assert.Contains("almost full", status.Reason); // the words the upload check uses too
    }

    [Fact]
    public async Task Status_FullQuota_SaysUploadsNotAccepted_WithTheQuotaReason()
    {
        await using var server = ServerWithDisk(freeBytes: 1000 * Gb);
        await server.SetupAsync();
        var adminId = await server.GetUserIdAsync(ApiTestServer.MemberName);
        await server.SetQuotaAsync(adminId, quotaBytes: 3 * Mb);
        await server.AddAssetAsync(adminId, new string('a', 64), sizeBytes: 3 * Mb);

        var status = await GetStatusAsync(server, setUp: false);

        Assert.Equal(0, status.RoomBytes);
        Assert.False(status.UploadsAccepted);
        Assert.Contains("Your storage is full", status.Reason);
    }

    [Fact]
    public async Task Status_TrashedPhotosStillCountAsUsed()
    {
        await using var server = ServerWithDisk(freeBytes: 1000 * Gb);
        await server.SetupAsync();
        var adminId = await server.GetUserIdAsync(ApiTestServer.MemberName);
        await server.SetQuotaAsync(adminId, quotaBytes: 10 * Mb);
        await server.AddAssetAsync(adminId, new string('a', 64), sizeBytes: 4 * Mb, inTrash: true);

        var status = await GetStatusAsync(server, setUp: false);

        Assert.Equal(4 * Mb, status.UserUsedBytes);
        Assert.Equal(6 * Mb, status.RoomBytes);
    }

    [Fact]
    public async Task Status_UserUsedBytes_IgnoresOtherUsersPhotos()
    {
        await using var server = ServerWithDisk(freeBytes: 1000 * Gb);
        await server.SetupAsync();
        var otherUserId = await server.CreateUserAsync("other");
        await server.AddAssetAsync(otherUserId, new string('a', 64), sizeBytes: 50 * Mb);

        var status = await GetStatusAsync(server, setUp: false);

        Assert.Equal(0, status.UserUsedBytes);
        Assert.Null(status.UserQuotaBytes);
    }

    [Fact]
    public async Task Status_ListsTheSameTypesTheUploadAccepts()
    {
        await using var server = ServerWithDisk(freeBytes: 1000 * Gb);

        var status = await GetStatusAsync(server);

        // The list is the one the upload check reads its types from: the same MIME types, each once.
        Assert.Equal(
            MediaTypeDetector.Supported.Select(t => t.MimeType).Distinct().Order(),
            status.AcceptedMimeTypes.Order());
        Assert.Contains("image/jpeg", status.AcceptedMimeTypes);
        Assert.Contains("image/heic", status.AcceptedMimeTypes);
        Assert.Contains("video/mp4", status.AcceptedMimeTypes);
    }

    [Fact]
    public async Task Status_ShowsMaxUploadSizeAndMaxHashes()
    {
        await using var server = ServerWithDisk(
            freeBytes: 1000 * Gb,
            extraSettings: new() { ["MaxUploadSizeMb"] = "7", ["MaxHashesPerCheck"] = "42" });

        var status = await GetStatusAsync(server);

        Assert.Equal(7 * Mb, status.MaxUploadSizeBytes);
        Assert.Equal(42, status.MaxHashesPerCheck);
    }

    // ----- Helpers -----

    /// <summary>A server whose disk always has the same free space (the real disk would make the numbers change).</summary>
    private static ApiTestServer ServerWithDisk(long freeBytes, Dictionary<string, string?>? extraSettings = null) =>
        new(extraSettings: extraSettings,
            configureServices: services => services.Replace(ServiceDescriptor.Singleton<IDiskSpace>(new FakeDiskSpace(freeBytes))));

    /// <param name="setUp">False when the test already ran setup (the admin exists); the helper only logs in.</param>
    private static async Task<ServerStatusResponse> GetStatusAsync(ApiTestServer server, bool setUp = true)
    {
        var tokens = setUp ? await server.SetupAndLoginAsync() : await server.LoginOkAsync();

        var response = await server.GetAsync(StatusUrl, tokens.AccessToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ServerStatusResponse>())!;
    }

    private sealed class FakeDiskSpace(long freeBytes) : IDiskSpace
    {
        public long GetFreeBytes(string path) => freeBytes;
    }
}
