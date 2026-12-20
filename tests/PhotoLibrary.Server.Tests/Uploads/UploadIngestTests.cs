using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Uploads;

namespace PhotoLibrary.Server.Tests.Uploads;

/// <summary>What happens when the last byte of an upload arrives (step 5c).</summary>
public sealed class UploadIngestTests
{
    // A photo taken on 15 July 2024 at 18:30 in India (+05:30), which is 13:00 UTC.
    private static readonly byte[] JulyPhoto = TestFiles.Jpeg("2024:07:15 18:30:00", "+05:30");

    [Fact]
    public async Task Full_upload_file_is_in_correct_month_folder_unchanged()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);

        await UploadWholeFileAsync(tus, JulyPhoto, "IMG_0001.jpg");

        var path = LibraryPath(server, "2024", "07", "IMG_0001.jpg");
        Assert.True(File.Exists(path), $"Missing: {path}");
        Assert.Equal(JulyPhoto, await File.ReadAllBytesAsync(path)); // the original is not changed
    }

    [Fact]
    public async Task Full_upload_asset_row_is_saved()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);

        await UploadWholeFileAsync(tus, JulyPhoto, "IMG_0001.jpg");

        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal(await server.GetUserIdAsync(ApiTestServer.MemberName), asset.OwnerId);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(JulyPhoto)), asset.Sha256);
        Assert.Equal("IMG_0001.jpg", asset.OriginalFileName);
        Assert.Equal("library/member/2024/07/IMG_0001.jpg", asset.RelativePath);
        Assert.Equal(AssetType.Photo, asset.Type);
        Assert.Equal("image/jpeg", asset.MimeType);
        Assert.Equal(JulyPhoto.Length, asset.SizeBytes);
        Assert.Equal(DateSource.Exif, asset.TakenAtSource);
        Assert.Equal(new DateTime(2024, 7, 15, 18, 30, 0), asset.TakenAtLocal);
        Assert.Equal(new DateTime(2024, 7, 15, 13, 0, 0), asset.TakenAtUtc);
        Assert.Equal(ThumbStatus.Pending, asset.ThumbStatus);
        Assert.Equal(await OnlyDeviceIdAsync(server), asset.SourceDeviceId);
        Assert.Equal(server.Clock.GetUtcNow().UtcDateTime, asset.UploadedAtUtc, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Uploaded_file_is_no_longer_missing_in_assets_check()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var tus = new TusTestClient(server.Client, tokens.AccessToken);

        await UploadWholeFileAsync(tus, JulyPhoto, "IMG_0001.jpg");

        // This is how the phone confirms the upload (plan B).
        var response = await server.CheckAssetsAsync(tokens.AccessToken, Convert.ToHexStringLower(SHA256.HashData(JulyPhoto)));
        var check = await response.Content.ReadFromJsonAsync<AssetCheckResponse>();
        Assert.Empty(check!.Missing);
    }

    [Fact]
    public async Task Uploads_tmp_is_empty_after_upload()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);

        await UploadWholeFileAsync(tus, JulyPhoto, "IMG_0001.jpg");

        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(server.StorageRoot, "uploads", "tmp")));
    }

    [Fact]
    public async Task Video_is_saved_as_video_in_its_month()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var video = TestFiles.Mp4(new DateTime(2025, 3, 10, 12, 0, 0, DateTimeKind.Utc));

        await UploadWholeFileAsync(tus, video, "VID_0001.mp4");

        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal(AssetType.Video, asset.Type);
        Assert.Equal("video/mp4", asset.MimeType);
        Assert.Equal(new DateTime(2025, 3, 10, 12, 0, 0), asset.TakenAtUtc);
        Assert.StartsWith("library/member/2025/03/", asset.RelativePath);
    }

    [Fact]
    public async Task Photo_without_exif_is_filed_by_phone_date()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);

        // TusTestClient sends lastModified = 3 July 2024.
        await UploadWholeFileAsync(tus, TestFiles.Jpeg(), "screenshot.jpg");

        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal(DateSource.FileDate, asset.TakenAtSource);
        Assert.Equal("library/member/2024/07/screenshot.jpg", asset.RelativePath);
    }

    [Fact]
    public async Task Same_name_in_month_gets_number_added()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var otherJulyPhoto = TestFiles.Jpeg("2024:07:20 09:00:00", "+05:30"); // different photo, same month

        await UploadWholeFileAsync(tus, JulyPhoto, "IMG_0001.jpg");
        await UploadWholeFileAsync(tus, otherJulyPhoto, "IMG_0001.jpg");

        Assert.Equal(JulyPhoto, await File.ReadAllBytesAsync(LibraryPath(server, "2024", "07", "IMG_0001.jpg")));
        Assert.Equal(otherJulyPhoto, await File.ReadAllBytesAsync(LibraryPath(server, "2024", "07", "IMG_0001 (1).jpg")));
        Assert.Equal(2, (await AllAssetsAsync(server)).Count);
    }

    [Fact]
    public async Task Wrong_hash_file_is_deleted_and_no_row_saved()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var metadata = TusTestClient.MetadataFor(JulyPhoto);
        metadata["sha256"] = Convert.ToHexStringLower(SHA256.HashData("something else"u8)); // the phone's hash is wrong

        await UploadWholeFileAsync(tus, JulyPhoto, metadata);

        await AssertNothingSavedAsync(server);
    }

    [Fact]
    public async Task Unsupported_type_file_is_deleted_and_no_row_saved()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var notAPhoto = "This is a text file with a .jpg name"u8.ToArray();

        await UploadWholeFileAsync(tus, notAPhoto, "holiday.jpg");

        await AssertNothingSavedAsync(server);
    }

    [Fact]
    public async Task Same_photo_saved_meanwhile_is_not_saved_twice()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var uploadUrl = await CreateOkAsync(tus, TusTestClient.MetadataFor(JulyPhoto), JulyPhoto.Length);

        // While this upload runs, the same photo is saved by another upload.
        await server.AddAssetAsync(await server.GetUserIdAsync(ApiTestServer.MemberName), Convert.ToHexStringLower(SHA256.HashData(JulyPhoto)));
        Assert.Equal(HttpStatusCode.NoContent, (await tus.PatchAsync(uploadUrl, 0, JulyPhoto)).StatusCode);

        Assert.Single(await AllAssetsAsync(server)); // only the row that was already there
        Assert.False(File.Exists(LibraryPath(server, "2024", "07", "IMG_0001.jpg")));
        AssertUploadsTmpEmpty(server);
    }

    [Fact]
    public async Task Quota_full_during_upload_file_is_not_saved()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var uploadUrl = await CreateOkAsync(tus, TusTestClient.MetadataFor(JulyPhoto), JulyPhoto.Length);

        // While this upload runs, the admin lowers the user's quota below the file size.
        await server.SetQuotaAsync(await server.GetUserIdAsync(ApiTestServer.MemberName), quotaBytes: 10);
        Assert.Equal(HttpStatusCode.NoContent, (await tus.PatchAsync(uploadUrl, 0, JulyPhoto)).StatusCode);

        await AssertNothingSavedAsync(server);
    }

    [Fact]
    public async Task Shutdown_during_saving_keeps_finished_file_in_uploads_tmp()
    {
        await using var server = ShuttingDownServer();
        var tus = await LoggedInTusAsync(server);
        var uploadUrl = await CreateOkAsync(tus, TusTestClient.MetadataFor(JulyPhoto), JulyPhoto.Length);

        Assert.Equal(HttpStatusCode.NoContent, (await tus.PatchAsync(uploadUrl, 0, JulyPhoto)).StatusCode);

        // Nothing is saved yet...
        Assert.Empty(await AllAssetsAsync(server));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(server.StorageRoot, "library"), "*", SearchOption.AllDirectories));

        // ...but the whole file is kept, so it can be finished on the next start.
        var uploadId = uploadUrl.ToString().Split('/').Last();
        var keptFile = Path.Combine(server.StorageRoot, "uploads", "tmp", uploadId);
        Assert.Equal(JulyPhoto, await File.ReadAllBytesAsync(keptFile));
    }

    [Fact]
    public async Task Shutdown_during_saving_is_logged_as_information_not_error()
    {
        await using var server = ShuttingDownServer();
        var tus = await LoggedInTusAsync(server);

        await UploadWholeFileAsync(tus, JulyPhoto, "IMG_0001.jpg");

        var log = await server.ReadLogAsync();
        Assert.Contains("[INF] Saving upload", log);
        Assert.Contains("stopped because the server is shutting down", log);
        Assert.DoesNotContain("[ERR]", log);
    }

    // ----- Helpers -----

    /// <summary>A server that acts as if it has just started to shut down.</summary>
    private static ApiTestServer ShuttingDownServer() =>
        new(configureServices: services => services.Replace(
            ServiceDescriptor.Singleton(new ServerStopping(new CancellationToken(canceled: true)))));

    private static async Task<TusTestClient> LoggedInTusAsync(ApiTestServer server)
    {
        var tokens = await server.SetupAndLoginAsync();
        return new TusTestClient(server.Client, tokens.AccessToken);
    }

    private static Task UploadWholeFileAsync(TusTestClient tus, byte[] file, string fileName) =>
        UploadWholeFileAsync(tus, file, TusTestClient.MetadataFor(file, fileName));

    /// <summary>Starts an upload and sends the whole file in one PATCH, like a phone on good Wi-Fi.</summary>
    private static async Task UploadWholeFileAsync(TusTestClient tus, byte[] file, Dictionary<string, string> metadata)
    {
        var uploadUrl = await CreateOkAsync(tus, metadata, file.Length);
        var response = await tus.PatchAsync(uploadUrl, 0, file);

        // Always the normal tus answer, also when the server did not keep the file (plan B).
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<Uri> CreateOkAsync(TusTestClient tus, Dictionary<string, string> metadata, long length)
    {
        var response = await tus.CreateAsync(length, metadata);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return response.Headers.Location!;
    }

    private static string LibraryPath(ApiTestServer server, string year, string month, string fileName) =>
        Path.Combine(server.StorageRoot, "library", "member", year, month, fileName);

    private static Task<List<Asset>> AllAssetsAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((db, _) => db.Assets.AsNoTracking().ToListAsync());

    private static Task<Guid> OnlyDeviceIdAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((db, _) => db.Devices.Select(d => d.Id).SingleAsync());

    private static async Task AssertNothingSavedAsync(ApiTestServer server)
    {
        Assert.Empty(await AllAssetsAsync(server));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(server.StorageRoot, "library"), "*", SearchOption.AllDirectories));
        AssertUploadsTmpEmpty(server);
    }

    private static void AssertUploadsTmpEmpty(ApiTestServer server) =>
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(server.StorageRoot, "uploads", "tmp")));
}
