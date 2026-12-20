using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Uploads;
using PhotoLibrary.Server.Uploads;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.StartupCheck;

/// <summary>
/// Startup check, part (a): finished uploads left in uploads/tmp are saved on the next start.
/// <para>
/// How the tests make the "power cut": a first server acts as if it is shutting down, so a finished
/// upload stays in uploads/tmp (like a laptop switched off right after a backup). Then a second server
/// starts on the same storage root, and we look at what the startup check did.
/// </para>
/// </summary>
public sealed class LeftoverUploadTests
{
    // A photo taken on 15 July 2024 at 18:30 in India (+05:30).
    private static readonly byte[] JulyPhoto = TestFiles.Jpeg("2024:07:15 18:30:00", "+05:30");

    [Fact]
    public async Task Finished_upload_left_in_tmp_is_saved_on_next_start()
    {
        using var storageRoot = new TempFolder();
        await LeaveFinishedUploadsAsync(storageRoot.Path, Upload(JulyPhoto, "IMG_0001.jpg"));

        await using var server = new ApiTestServer(storageRoot.Path);

        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal(Hash(JulyPhoto), asset.Sha256);
        Assert.Equal("IMG_0001.jpg", asset.OriginalFileName);
        Assert.Equal("library/member/2024/07/IMG_0001.jpg", asset.RelativePath);
        Assert.Null(asset.SourceDeviceId); // the phone is not known at start

        var file = Path.Combine(storageRoot.Path, "library", "member", "2024", "07", "IMG_0001.jpg");
        Assert.Equal(JulyPhoto, await File.ReadAllBytesAsync(file)); // the original is not changed
    }

    [Fact]
    public async Task Finished_upload_is_removed_from_tmp_after_start()
    {
        using var storageRoot = new TempFolder();
        await LeaveFinishedUploadsAsync(storageRoot.Path, Upload(JulyPhoto));

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.Empty(Directory.EnumerateFileSystemEntries(UploadsTmp(storageRoot.Path)));
    }

    [Fact]
    public async Task Finished_upload_saved_at_start_waits_for_thumbnails()
    {
        using var storageRoot = new TempFolder();
        await LeaveFinishedUploadsAsync(storageRoot.Path, Upload(JulyPhoto));

        await using var server = new ApiTestServer(storageRoot.Path); // the thumbnail job is off here

        Assert.Equal(ThumbStatus.Pending, Assert.Single(await AllAssetsAsync(server)).ThumbStatus);
    }

    [Fact]
    public async Task Finished_upload_already_in_library_is_thrown_away_on_start()
    {
        using var storageRoot = new TempFolder();
        await using (var first = ShuttingDownServer(storageRoot.Path))
        {
            var tus = await LoggedInTusAsync(first);
            await UploadWholeFileAsync(tus, TusTestClient.MetadataFor(JulyPhoto), JulyPhoto);

            // Meanwhile the same photo was saved by another upload.
            await first.AddAssetAsync(await first.GetUserIdAsync(ApiTestServer.MemberName), Hash(JulyPhoto));
        }

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.Single(await AllAssetsAsync(server)); // only the row that was already there
        Assert.Empty(Directory.EnumerateFileSystemEntries(UploadsTmp(storageRoot.Path)));
        Assert.Empty(LibraryFiles(storageRoot.Path));
    }

    [Fact]
    public async Task Finished_upload_with_wrong_hash_is_thrown_away_on_start()
    {
        using var storageRoot = new TempFolder();
        var upload = Upload(JulyPhoto);
        upload.Metadata["sha256"] = Hash("something else"u8.ToArray()); // the phone's hash is wrong
        await LeaveFinishedUploadsAsync(storageRoot.Path, upload);

        await using var server = new ApiTestServer(storageRoot.Path);

        Assert.Empty(await AllAssetsAsync(server));
        Assert.Empty(Directory.EnumerateFileSystemEntries(UploadsTmp(storageRoot.Path)));
        Assert.Empty(LibraryFiles(storageRoot.Path));
    }

    [Fact]
    public async Task Unfinished_upload_is_left_in_tmp_on_start()
    {
        using var storageRoot = new TempFolder();
        var firstHalf = JulyPhoto[..(JulyPhoto.Length / 2)];
        string uploadId;

        // First run: the phone sends only half of the file, then the server stops.
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            var tus = await LoggedInTusAsync(first);
            var uploadUrl = await CreateOkAsync(tus, TusTestClient.MetadataFor(JulyPhoto), JulyPhoto.Length);
            Assert.Equal(HttpStatusCode.NoContent, (await tus.PatchAsync(uploadUrl, 0, firstHalf)).StatusCode);
            uploadId = UploadId(uploadUrl);
        }

        await using var server = new ApiTestServer(storageRoot.Path);

        // Nothing is saved, the half file is still there, and the phone can continue where it stopped.
        Assert.Empty(await AllAssetsAsync(server));
        Assert.Equal(firstHalf, await File.ReadAllBytesAsync(Path.Combine(UploadsTmp(storageRoot.Path), uploadId)));

        var tokens = await server.LoginOkAsync();
        var head = await new TusTestClient(server.Client, tokens.AccessToken)
            .HeadAsync(new Uri($"{TusTestClient.UploadsUrl}/{uploadId}", UriKind.Relative));
        Assert.Equal(firstHalf.Length, TusTestClient.GetOffset(head));
    }

    [Fact]
    public async Task Broken_upload_does_not_stop_the_others()
    {
        using var storageRoot = new TempFolder();
        var otherPhoto = TestFiles.Jpeg("2024:07:20 09:00:00", "+05:30");
        var ids = await LeaveFinishedUploadsAsync(
            storageRoot.Path,
            Upload(JulyPhoto, "broken.jpg"),
            Upload(otherPhoto, "good.jpg"));

        // Damage the first upload: its metadata (file name, hash) is lost.
        await File.WriteAllTextAsync(Path.Combine(UploadsTmp(storageRoot.Path), ids[0] + ".metadata"), "");

        await using var server = new ApiTestServer(storageRoot.Path);

        var asset = Assert.Single(await AllAssetsAsync(server));
        Assert.Equal("good.jpg", asset.OriginalFileName);
        Assert.Empty(Directory.EnumerateFileSystemEntries(UploadsTmp(storageRoot.Path))); // the broken one is thrown away
        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync()).StatusCode); // the server works
    }

    [Fact]
    public async Task Startup_check_writes_its_time_and_counts_to_the_log()
    {
        using var storageRoot = new TempFolder();
        await LeaveFinishedUploadsAsync(storageRoot.Path, Upload(JulyPhoto));

        await using var server = new ApiTestServer(storageRoot.Path);

        var log = await server.ReadLogAsync();
        Assert.Contains("[INF] Startup check: saved upload", log);
        Assert.Contains("[INF] Startup check finished in", log);
        Assert.Contains(
            "1 uploads saved, 0 uploads thrown away, 0 files adopted, 0 extra files deleted, 0 files left alone, 0 problems", log);
    }

    [Fact]
    public async Task Photo_saved_at_start_gets_thumbnails()
    {
        using var storageRoot = new TempFolder();
        await LeaveFinishedUploadsAsync(storageRoot.Path, Upload(TestImages.Jpeg(800, 600))); // a real picture, so thumbnails can be made

        await using var server = new ApiTestServer(storageRoot.Path, thumbnailJob: true);

        await WaitUntilAsync(
            async () => (await AllAssetsAsync(server)).SingleOrDefault()?.ThumbStatus == ThumbStatus.Ready,
            "the photo saved at start to be Ready");
    }

    // ----- Helpers -----

    /// <summary>
    /// First run: uploads each file completely, but the server is "shutting down", so every finished
    /// upload stays in uploads/tmp. Returns the upload ids, in the same order.
    /// </summary>
    private static async Task<List<string>> LeaveFinishedUploadsAsync(
        string storageRoot, params (byte[] File, Dictionary<string, string> Metadata)[] uploads)
    {
        var ids = new List<string>();
        await using var first = ShuttingDownServer(storageRoot);
        var tus = await LoggedInTusAsync(first);

        foreach (var (file, metadata) in uploads)
        {
            ids.Add(await UploadWholeFileAsync(tus, metadata, file));
        }

        Assert.Empty(await AllAssetsAsync(first)); // nothing saved yet
        return ids;
    }

    /// <summary>The file plus the metadata a phone would send for it.</summary>
    private static (byte[] File, Dictionary<string, string> Metadata) Upload(byte[] file, string fileName = "IMG_0001.jpg") =>
        (file, TusTestClient.MetadataFor(file, fileName));

    /// <summary>A server that acts as if it has just started to shut down.</summary>
    private static ApiTestServer ShuttingDownServer(string storageRoot) =>
        new(storageRoot, configureServices: services => services.Replace(
            ServiceDescriptor.Singleton(new ServerStopping(new CancellationToken(canceled: true)))));

    private static async Task<TusTestClient> LoggedInTusAsync(ApiTestServer server)
    {
        var tokens = await server.SetupAndLoginAsync();
        return new TusTestClient(server.Client, tokens.AccessToken);
    }

    /// <summary>Starts an upload and sends the whole file in one PATCH. Returns the upload id.</summary>
    private static async Task<string> UploadWholeFileAsync(TusTestClient tus, Dictionary<string, string> metadata, byte[] file)
    {
        var uploadUrl = await CreateOkAsync(tus, metadata, file.Length);
        Assert.Equal(HttpStatusCode.NoContent, (await tus.PatchAsync(uploadUrl, 0, file)).StatusCode);
        return UploadId(uploadUrl);
    }

    private static async Task<Uri> CreateOkAsync(TusTestClient tus, Dictionary<string, string> metadata, long length)
    {
        var response = await tus.CreateAsync(length, metadata);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return response.Headers.Location!;
    }

    private static string UploadId(Uri uploadUrl) => uploadUrl.ToString().Split('/').Last();

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string UploadsTmp(string storageRoot) => Path.Combine(storageRoot, "uploads", "tmp");

    private static IEnumerable<string> LibraryFiles(string storageRoot) =>
        Directory.EnumerateFiles(Path.Combine(storageRoot, "library"), "*", SearchOption.AllDirectories);
}
