using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Thumbnails;
using PhotoLibrary.UploadTool;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Admin;

/// <summary>GET /api/v1/admin/library-report: the health check of the whole library.</summary>
public sealed class LibraryReportTests
{
    private const string ReportPath = "/api/v1/admin/library-report";

    [Fact]
    public async Task WithoutLogin_Returns401()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync(ReportPath, accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task UserWhoIsNotAdmin_Returns403()
    {
        await using var server = await StartAsync();
        await server.CreateUserAsync("other", "another long password");
        var login = await server.LoginAsync("other", "another long password");
        var tokens = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;

        var response = await server.GetAsync(ReportPath, tokens.AccessToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task EmptyLibrary_ReportsOnlyZeros()
    {
        await using var server = await StartAsync();

        var report = await GetReportAsync(server);

        Assert.Equal(0, report.Assets);
        Assert.Equal(0, report.FilesInLibrary);
        Assert.Empty(report.Failed);
    }

    [Fact]
    public async Task PhotosAndVideos_AreCountedByThumbnailStatus()
    {
        await using var server = await StartAsync();
        await AddAssetAsync(server, TestImages.Jpeg(400, 300));
        await AddAssetAsync(server, TestImages.Jpeg(300, 200));
        await AddAssetAsync(server, TestFiles.Jpeg()); // starts like a JPEG, but has no picture: will fail
        await AddAssetAsync(server, TestFiles.Mp4(DateTime.UtcNow), AssetType.Video);
        await RunThumbnailBatchAsync(server);

        var report = await GetReportAsync(server);

        Assert.Equal(4, report.Assets);
        Assert.Equal(3, report.Photos);
        Assert.Equal(2, report.PhotosReady);
        Assert.Equal(0, report.PhotosPending);
        Assert.Equal(1, report.PhotosFailed);
        Assert.Equal(1, report.Videos);
        Assert.Equal(1, report.VideosPending); // video thumbnails come in Phase 5
        Assert.Equal(4, report.FilesInLibrary);
        Assert.Equal(0, report.RowsWithoutFile);
        Assert.Equal(0, report.FilesWithoutRow);
    }

    [Fact]
    public async Task LibraryReport_CountsRememberedFingerprintsPerUser()
    {
        await using var server = await StartAsync();
        await server.CreateUserAsync("other", "another long password");
        var adminId = await server.GetUserIdAsync(ApiTestServer.AdminName);
        var otherId = await server.GetUserIdAsync("other");
        await server.WithDatabaseAsync(async (db, _) =>
        {
            foreach (var (owner, number) in new[] { (adminId, 1), (adminId, 2), (adminId, 3), (otherId, 4) })
            {
                db.DeletedFingerprints.Add(new PhotoLibrary.Data.Entities.DeletedFingerprint
                {
                    OwnerId = owner, Sha256 = number.ToString("x64"), DeletedAtUtc = DateTime.UtcNow,
                });
            }
            return await db.SaveChangesAsync();
        });

        var report = await GetReportAsync(server);

        Assert.Equal(4, report.DeletedFingerprints);
        Assert.Equal(
            [(ApiTestServer.AdminName, 3), ("other", 1)],
            report.DeletedFingerprintsPerUser.Select(u => (u.UserName, u.Count)).ToList());
        Assert.Equal(0, report.Assets); // fingerprints are no photos
    }

    [Fact]
    public async Task FailedPhoto_IsListedWithTheReason()
    {
        await using var server = await StartAsync();
        var broken = await AddAssetAsync(server, TestFiles.Jpeg());
        await AddAssetAsync(server, TestImages.Jpeg(400, 300));
        await RunThumbnailBatchAsync(server);

        var report = await GetReportAsync(server);

        var failed = Assert.Single(report.Failed);
        Assert.Equal(broken, failed.Id);
        Assert.False(string.IsNullOrWhiteSpace(failed.Reason));
    }

    [Fact]
    public async Task RowWhoseFileIsMissing_IsCounted()
    {
        await using var server = await StartAsync();
        await AddAssetAsync(server, fileBytes: null); // a row, but no file

        var report = await GetReportAsync(server);

        Assert.Equal(1, report.RowsWithoutFile);
        Assert.Equal(0, report.FilesInLibrary);
    }

    [Fact]
    public async Task FileWithoutRow_IsCounted()
    {
        await using var server = await StartAsync();
        var extraFile = Path.Combine(server.StorageRoot, "library", "admin", "2026", "12", "extra.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(extraFile)!);
        await File.WriteAllBytesAsync(extraFile, TestImages.Jpeg(400, 300));

        var report = await GetReportAsync(server);

        Assert.Equal(1, report.FilesInLibrary);
        Assert.Equal(1, report.FilesWithoutRow);
    }

    /// <summary>
    /// The Phase 1 gate in small: a folder like C:\TestPhotos is backed up with the upload tool,
    /// the thumbnail job runs, and the report shows the numbers we expect.
    /// </summary>
    [Fact]
    public async Task BackupOfTestFolder_GivesTheExpectedReport()
    {
        await using var server = await StartAsync();
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.Path);
        var photo = TestImages.Jpeg(400, 300);
        await File.WriteAllBytesAsync(Path.Combine(folder.Path, "IMG_0001.jpg"), photo);
        await File.WriteAllBytesAsync(Path.Combine(folder.Path, "IMG_0001 - Copy.jpg"), photo); // same photo, other name
        await File.WriteAllBytesAsync(Path.Combine(folder.Path, "IMG-WA0001.jpg"), TestImages.Jpeg(300, 200)); // no EXIF date
        await File.WriteAllBytesAsync(Path.Combine(folder.Path, "IMG_0002.heic"), TestImages.Heif(200, 100));
        await File.WriteAllBytesAsync(Path.Combine(folder.Path, "VID_0001.mp4"), TestFiles.Mp4(DateTime.UtcNow));

        var firstRun = await RunUploadToolAsync(server, folder.Path);
        await RunThumbnailBatchAsync(server);
        var report = await GetReportAsync(server);
        var secondRun = await RunUploadToolAsync(server, folder.Path);

        // 5 files in the folder, but the copy is the same photo: 4 different files.
        Assert.Equal(5, firstRun.Found);
        Assert.Equal(1, firstRun.SameFileInFolder);
        Assert.Equal(4, firstRun.Uploaded);
        Assert.Empty(firstRun.NotSaved);

        Assert.Equal(4, report.Assets);
        Assert.Equal(3, report.PhotosReady); // the two JPEGs and the HEIC
        Assert.Equal(1, report.VideosPending);
        Assert.Equal(0, report.PhotosFailed);
        Assert.Equal(0, report.DuplicateHashes);
        Assert.Equal(4, report.FilesInLibrary);
        Assert.Equal(0, report.RowsWithoutFile);
        Assert.Equal(0, report.FilesWithoutRow);

        // The second run sends nothing.
        Assert.Equal(4, secondRun.AlreadyOnServer);
        Assert.Equal(0, secondRun.Uploaded);
    }

    // ----- Helpers -----

    private static async Task<LibraryReportResponse> GetReportAsync(ApiTestServer server)
    {
        var tokens = await server.LoginOkAsync();
        var response = await server.GetAsync(ReportPath, tokens.AccessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LibraryReportResponse>())!;
    }

    private static Task<ThumbnailBatchResult> RunThumbnailBatchAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((_, services) =>
            services.GetRequiredService<ThumbnailService>().ProcessBatchAsync(CancellationToken.None));

    private static Task<UploadSummary> RunUploadToolAsync(ApiTestServer server, string folder)
    {
        var options = new UploadToolOptions(
            Server: server.Client.BaseAddress!,
            UserName: ApiTestServer.AdminName,
            Folder: folder,
            Recursive: false,
            DeviceName: "Test PC",
            ChunkSizeBytes: 8 * 1024 * 1024,
            CheckBatchSize: UploadToolOptions.DefaultCheckBatchSize);

        return new FolderUploader(server.Client, TextWriter.Null)
            .RunAsync(options, ApiTestServer.AdminPassword, CancellationToken.None);
    }
}
