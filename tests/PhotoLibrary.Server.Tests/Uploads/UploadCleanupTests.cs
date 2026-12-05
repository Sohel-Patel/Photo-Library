using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Uploads;

namespace PhotoLibrary.Server.Tests.Uploads;

/// <summary>
/// Step 5d: deleting unfinished uploads that got no data for UploadExpirationHours.
/// tusdotnet uses the real clock for this, so the tests set an expiry time in the past
/// instead of waiting 7 days.
/// </summary>
public sealed class UploadCleanupTests
{
    private static readonly byte[] Photo = TestFiles.Jpeg("2024:07:15 18:30:00", "+05:30");

    [Fact]
    public async Task Expired_unfinished_upload_is_deleted()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var uploadId = await StartHalfUploadAsync(tus);
        await ExpireAsync(server.StorageRoot, uploadId);

        var removed = await RunCleanupAsync(server);

        Assert.Equal(1, removed);
        Assert.Empty(FilesOfUpload(server.StorageRoot, uploadId));
        Assert.Equal(HttpStatusCode.NotFound, (await tus.HeadAsync(UploadUrl(uploadId))).StatusCode);
    }

    [Fact]
    public async Task Unfinished_upload_that_has_not_expired_is_kept()
    {
        await using var server = new ApiTestServer();
        var tus = await LoggedInTusAsync(server);
        var uploadId = await StartHalfUploadAsync(tus);

        var removed = await RunCleanupAsync(server);

        Assert.Equal(0, removed);
        var head = await tus.HeadAsync(UploadUrl(uploadId));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(Photo.Length / 2, TusTestClient.GetOffset(head)); // the phone can still continue
    }

    [Fact]
    public async Task Finished_upload_kept_after_shutdown_is_never_deleted()
    {
        // A server that is shutting down keeps the finished file in uploads/tmp (step 5c).
        await using var server = new ApiTestServer(configureServices: services => services.Replace(
            ServiceDescriptor.Singleton(new ServerStopping(new CancellationToken(canceled: true)))));
        var tus = await LoggedInTusAsync(server);
        var create = await tus.CreateForAsync(Photo);
        var uploadId = create.Headers.Location!.ToString().Split('/').Last();
        Assert.Equal(HttpStatusCode.NoContent, (await tus.PatchAsync(create.Headers.Location!, 0, Photo)).StatusCode);
        await ExpireAsync(server.StorageRoot, uploadId);

        var removed = await RunCleanupAsync(server);

        Assert.Equal(0, removed);
        Assert.Equal(Photo, await File.ReadAllBytesAsync(Path.Combine(server.StorageRoot, "uploads", "tmp", uploadId)));
    }

    [Fact]
    public async Task Expired_upload_is_deleted_when_server_starts()
    {
        using var storage = new TempFolder();
        string uploadId;

        // First run: an upload is started, then the laptop is switched off for more than 7 days.
        await using (var firstRun = new ApiTestServer(storage.Path))
        {
            var tus = await LoggedInTusAsync(firstRun);
            uploadId = await StartHalfUploadAsync(tus);
        }
        await ExpireAsync(storage.Path, uploadId);
        Assert.NotEmpty(FilesOfUpload(storage.Path, uploadId));

        // Next start: the clean-up runs before the server accepts requests.
        await using var secondRun = new ApiTestServer(storage.Path);

        Assert.Empty(FilesOfUpload(storage.Path, uploadId));
    }

    // ----- Helpers -----

    private static async Task<TusTestClient> LoggedInTusAsync(ApiTestServer server)
    {
        var tokens = await server.SetupAndLoginAsync();
        return new TusTestClient(server.Client, tokens.AccessToken);
    }

    /// <summary>Starts an upload and sends only the first half, like a phone that lost its connection.</summary>
    private static async Task<string> StartHalfUploadAsync(TusTestClient tus)
    {
        var create = await tus.CreateForAsync(Photo);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var patch = await tus.PatchAsync(create.Headers.Location!, 0, Photo[..(Photo.Length / 2)]);
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        return create.Headers.Location!.ToString().Split('/').Last();
    }

    /// <summary>Sets the upload's expiry time to one hour ago, with the same store the server uses.</summary>
    private static Task ExpireAsync(string storageRoot, string uploadId) =>
        UploadStore.Open(Path.Combine(storageRoot, "uploads", "tmp"), ownerId: null)
            .SetExpirationAsync(uploadId, DateTimeOffset.UtcNow.AddHours(-1), CancellationToken.None);

    private static Task<int> RunCleanupAsync(ApiTestServer server) =>
        server.Factory.Services.GetRequiredService<UploadCleanup>().RemoveExpiredAsync(CancellationToken.None);

    /// <summary>The data file and tusdotnet's extra files (metadata, length, expiry, ...) of one upload.</summary>
    private static string[] FilesOfUpload(string storageRoot, string uploadId) =>
        Directory.GetFiles(Path.Combine(storageRoot, "uploads", "tmp"), uploadId + "*");

    private static Uri UploadUrl(string uploadId) => new($"{TusTestClient.UploadsUrl}/{uploadId}", UriKind.Relative);
}
