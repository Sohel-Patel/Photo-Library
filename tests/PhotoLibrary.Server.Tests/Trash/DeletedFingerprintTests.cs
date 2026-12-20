using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Uploads;
using PhotoLibrary.Server.Trash;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Trash;

/// <summary>
/// "A photo deleted forever is not backed up again" (task 3.6a): the server remembers the fingerprint (SHA-256) of
/// every item deleted forever, tells the phone about it in assets/check, and refuses to upload it again.
/// </summary>
public sealed class DeletedFingerprintTests
{
    private static readonly byte[] Photo = TestImages.Jpeg(400, 300);
    private static readonly byte[] OtherPhoto = TestImages.Jpeg(500, 300);

    // ----- Writing the fingerprint -----

    [Fact]
    public async Task DeleteForever_RemembersTheFingerprint()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await UploadAsync(server, token, Photo);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
        var before = server.Clock.GetUtcNow().UtcDateTime;

        var response = await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var fingerprint = Assert.Single(await FingerprintsAsync(server));
        Assert.Equal(await MemberIdAsync(server), fingerprint.OwnerId);
        Assert.Equal(Hash(Photo), fingerprint.Sha256);
        Assert.Equal(before, fingerprint.DeletedAtUtc, TimeSpan.FromSeconds(1));
        Assert.Empty(await server.WithDatabaseAsync((db, _) => db.Assets.ToListAsync())); // and the row is gone
    }

    [Fact]
    public async Task EmptyTrash_RemembersEveryFingerprint()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var first = await UploadAsync(server, token, Photo);
        var second = await UploadAsync(server, token, OtherPhoto);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{first}", token);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{second}", token);

        var response = await SendAsync(server, HttpMethod.Post, "/api/v1/trash/empty", token);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode); // the purge finishes in the background
        await WaitUntilAsync(async () => (await FingerprintsAsync(server)).Count == 2, "both fingerprints are saved");
        var hashes = (await FingerprintsAsync(server)).Select(f => f.Sha256).Order().ToList();
        Assert.Equal(new[] { Hash(Photo), Hash(OtherPhoto) }.Order().ToList(), hashes);
    }

    [Fact]
    public async Task AutomaticPurgeAfter30Days_RemembersTheFingerprint()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await UploadAsync(server, token, Photo);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);

        server.Clock.Advance(TimeSpan.FromDays(31)); // the timer's pass starts by itself, as on a real server

        await WaitUntilAsync(async () => (await FingerprintsAsync(server)).Count == 1, "the pass saves the fingerprint");
        Assert.Equal(Hash(Photo), Assert.Single(await FingerprintsAsync(server)).Sha256);
        Assert.Empty(await AssetsAsync(server));
    }

    [Fact]
    public async Task PowerCutAfterFileDeleted_FingerprintIsSavedOnTheNextPass()
    {
        using var storageRoot = new TempFolder();
        Guid id;
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            Assert.Equal(HttpStatusCode.Created, (await first.SetupAsync()).StatusCode);
            id = await UploadAsync(first, await TokenAsync(first), Photo);
            await TrashTests.MarkForPurgeAsync(first, id); // the note was saved...
            await first.WithDatabaseAsync((db, _) => db.Assets.Where(a => a.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.DeletedAtUtc, DateTime.UtcNow)));
            var asset = await GetAssetAsync(first, id);
            File.Delete(Path.Combine(first.StorageRoot, asset.RelativePath)); // ...the file went, then the power too
            Assert.Empty(await FingerprintsAsync(first)); // nothing remembered yet
        }

        await using var second = new ApiTestServer(storageRoot.Path); // its first pass finishes the item

        Assert.Equal(Hash(Photo), Assert.Single(await FingerprintsAsync(second)).Sha256);
        Assert.Empty(await AssetsAsync(second));
    }

    [Fact]
    public async Task DeletingTheSamePhotoForeverTwice_KeepsOneFingerprint()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await UploadAsync(server, token, Photo);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);

        // The same photo gets a row again (for example copied by hand) and goes to the trash and away once more.
        server.Clock.Advance(TimeSpan.FromHours(2));
        var adminId = await MemberIdAsync(server);
        await server.AddAssetAsync(adminId, Hash(Photo), inTrash: true);
        token = await TokenAsync(server); // the first one ran out with the clock
        var response = await SendAsync(server, HttpMethod.Post, "/api/v1/trash/empty", token);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await WaitUntilAsync(async () => (await AssetsAsync(server)).Count == 0, "the second item is deleted forever");

        var fingerprint = Assert.Single(await FingerprintsAsync(server));
        Assert.Equal(server.Clock.GetUtcNow().UtcDateTime, fingerprint.DeletedAtUtc, TimeSpan.FromSeconds(1)); // newest date
    }

    // ----- assets/check -----

    [Fact]
    public async Task Check_DeletedForeverPhoto_IsNotMissing_AndIsListedAsDeleted()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await UploadAsync(server, token, Photo);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);
        var neverSeen = Hash(OtherPhoto);

        var answer = await CheckAsync(server, token, Hash(Photo), neverSeen);

        Assert.Equal([neverSeen], answer.Missing); // only the photo the server never saw is to be uploaded
        Assert.Equal([Hash(Photo)], answer.DeletedOnServer);
    }

    [Fact]
    public async Task Check_PhotoInTheTrash_IsNeitherMissingNorDeleted()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await UploadAsync(server, token, Photo);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);

        var answer = await CheckAsync(server, token, Hash(Photo));

        Assert.Empty(answer.Missing);
        Assert.Empty(answer.DeletedOnServer);
    }

    [Fact]
    public async Task Check_AnotherUsersDeletedPhoto_IsStillMissingForMe()
    {
        await using var server = await StartAsync();
        var adminToken = await TokenAsync(server);
        await server.CreateUserAsync("other");
        var otherToken = await OtherUserTokenAsync(server);
        var id = await UploadAsync(server, adminToken, Photo);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", adminToken);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", adminToken);

        var answer = await CheckAsync(server, otherToken, Hash(Photo));

        Assert.Equal([Hash(Photo)], answer.Missing); // a family member with the same photo still backs it up
        Assert.Empty(answer.DeletedOnServer);
    }

    // ----- Uploads -----

    [Fact]
    public async Task UploadStart_DeletedForeverPhoto_IsRefusedWith409()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await UploadAsync(server, token, Photo);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);

        var create = await new TusTestClient(server.Client, token).CreateForAsync(Photo);

        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Contains("deleted this file forever", await create.Content.ReadAsStringAsync());
        Assert.Empty(await AssetsAsync(server));
    }

    [Fact]
    public async Task UploadFinish_DeletedForeverPhoto_IsNotSaved()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var tus = new TusTestClient(server.Client, token);
        var create = await tus.CreateForAsync(Photo); // the upload starts while the photo is still allowed
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        // Meanwhile the user deleted the same photo forever (here: the fingerprint is simply there).
        var adminId = await MemberIdAsync(server);
        await server.WithDatabaseAsync(async (db, _) =>
        {
            db.DeletedFingerprints.Add(new DeletedFingerprint { OwnerId = adminId, Sha256 = Hash(Photo), DeletedAtUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var patch = await tus.PatchAsync(create.Headers.Location!, 0, Photo);

        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode); // the normal tus answer, the phone then asks "check"
        Assert.Empty(await AssetsAsync(server));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(server.StorageRoot, "library"), "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(server.StorageRoot, "uploads", "tmp")));
    }

    // ----- Startup check -----

    [Fact]
    public async Task StartupCheck_AdoptedFileRemovesItsFingerprint()
    {
        using var storageRoot = new TempFolder();
        var photo = TestFiles.Jpeg("2024:07:15 18:30:00", "+05:30");
        await using (var first = new ApiTestServer(storageRoot.Path))
        {
            Assert.Equal(HttpStatusCode.Created, (await first.SetupAsync()).StatusCode);
            var token = await TokenAsync(first);
            var id = await UploadAsync(first, token, photo);
            await SendAsync(first, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
            await SendAsync(first, HttpMethod.Delete, $"/api/v1/trash/{id}", token);
            Assert.Single(await FingerprintsAsync(first));

            // Someone copies the file back into the library by hand, with no row.
            var folder = Path.Combine(storageRoot.Path, "library", "member", "2024", "07");
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, "IMG_back.jpg"), photo);
        }

        await using var second = new ApiTestServer(storageRoot.Path);

        var asset = Assert.Single(await AssetsAsync(second)); // adopted: it was put there on purpose
        Assert.Equal(Hash(photo), asset.Sha256);
        Assert.Empty(await FingerprintsAsync(second)); // back in the library, so no longer "deleted"
        var answer = await CheckAsync(second, await TokenAsync(second), Hash(photo));
        Assert.Empty(answer.Missing);
        Assert.Empty(answer.DeletedOnServer);
    }

    // ----- Forget (task 3.6b) -----

    [Fact]
    public async Task Forget_MakesThePhotoMissingAgain_AndItCanBeUploaded()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var id = await UploadAsync(server, token, Photo);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/assets/{id}", token);
        await SendAsync(server, HttpMethod.Delete, $"/api/v1/trash/{id}", token);
        Assert.Equal(HttpStatusCode.Conflict, (await new TusTestClient(server.Client, token).CreateForAsync(Photo)).StatusCode);

        var forget = await ForgetAsync(server, token, Hash(Photo));

        Assert.Equal(HttpStatusCode.OK, forget.StatusCode);
        Assert.Equal(1, (await forget.Content.ReadFromJsonAsync<AssetForgetResponse>())!.Forgotten);
        var answer = await CheckAsync(server, token, Hash(Photo));
        Assert.Equal([Hash(Photo)], answer.Missing);
        Assert.Empty(answer.DeletedOnServer);
        await UploadAsync(server, token, Photo); // and the upload works again
        Assert.Single(await AssetsAsync(server));
    }

    [Fact]
    public async Task Forget_OnlyRemovesMyOwnFingerprints()
    {
        await using var server = await StartAsync();
        var adminToken = await TokenAsync(server);
        await server.CreateUserAsync("other");
        var otherToken = await OtherUserTokenAsync(server);
        var otherId = await server.GetUserIdAsync("other");
        await server.WithDatabaseAsync(async (db, _) =>
        {
            db.DeletedFingerprints.Add(new DeletedFingerprint { OwnerId = otherId, Sha256 = Hash(Photo), DeletedAtUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });

        var forget = await ForgetAsync(server, adminToken, Hash(Photo)); // the admin has no such fingerprint

        Assert.Equal(0, (await forget.Content.ReadFromJsonAsync<AssetForgetResponse>())!.Forgotten);
        Assert.Equal([Hash(Photo)], (await CheckAsync(server, otherToken, Hash(Photo))).DeletedOnServer); // still there
    }

    [Fact]
    public async Task Forget_UnknownFingerprint_IsNotAnError()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);

        var first = await ForgetAsync(server, token, Hash(Photo), Hash(Photo).ToUpperInvariant()); // twice, other case
        var second = await ForgetAsync(server, token, Hash(Photo));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(0, (await second.Content.ReadFromJsonAsync<AssetForgetResponse>())!.Forgotten);
    }

    [Fact]
    public async Task Forget_TooManyOrBadHashes_Returns400()
    {
        await using var server = await StartAsync();
        var token = await TokenAsync(server);
        var tooMany = Enumerable.Range(0, 100_000).Select(i => i.ToString("x64")).ToArray(); // far over the limit

        Assert.Equal(HttpStatusCode.BadRequest, (await ForgetAsync(server, token)).StatusCode); // none
        Assert.Equal(HttpStatusCode.BadRequest, (await ForgetAsync(server, token, "not-a-hash")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ForgetAsync(server, token, tooMany)).StatusCode);
    }

    [Fact]
    public async Task Forget_WithoutLogin_Returns401()
    {
        await using var server = await StartAsync();

        var response = await ForgetAsync(server, null, Hash(Photo));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ----- What is stored -----

    [Fact]
    public async Task FingerprintTable_HasNoFileNameOrOtherPhotoData()
    {
        await using var server = await StartAsync();

        var columns = await server.WithDatabaseAsync(async (db, _) =>
        {
            var names = new List<string>();
            await db.Database.OpenConnectionAsync();
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT name FROM pragma_table_info('DeletedFingerprints')";
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    names.Add(reader.GetString(0));
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
            return names;
        });

        Assert.Equal(["DeletedAtUtc", "OwnerId", "Sha256"], columns.Order().ToList());
    }

    // ----- Helpers -----

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static Task<List<DeletedFingerprint>> FingerprintsAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((db, _) => db.DeletedFingerprints.AsNoTracking().ToListAsync());

    private static Task<List<Asset>> AssetsAsync(ApiTestServer server) => AllAssetsAsync(server);

    private static Task<Guid> MemberIdAsync(ApiTestServer server) => server.GetUserIdAsync(ApiTestServer.MemberName);

    private static async Task<string> TokenAsync(ApiTestServer server) => (await server.LoginOkAsync()).AccessToken;

    private static async Task<string> OtherUserTokenAsync(ApiTestServer server)
    {
        var response = await server.LoginAsync(userName: "other", password: "another long password");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PhotoLibrary.Contracts.Auth.TokenResponse>())!.AccessToken;
    }

    private static Task<HttpResponseMessage> SendAsync(ApiTestServer server, HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return server.Client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> ForgetAsync(ApiTestServer server, string? token, params string[] hashes)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/assets/deleted/forget")
        {
            Content = JsonContent.Create(new AssetForgetRequest { Hashes = [.. hashes] }),
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return server.Client.SendAsync(request);
    }

    private static async Task<AssetCheckResponse> CheckAsync(ApiTestServer server, string token, params string[] hashes)
    {
        var response = await server.CheckAssetsAsync(token, hashes);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AssetCheckResponse>())!;
    }

    /// <summary>Uploads a photo the normal way (tus) and returns its id.</summary>
    private static async Task<Guid> UploadAsync(ApiTestServer server, string token, byte[] photo)
    {
        var before = (await AllAssetsAsync(server)).Select(a => a.Id).ToHashSet();
        var tus = new TusTestClient(server.Client, token);
        var create = await tus.CreateForAsync(photo);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        await tus.PatchAsync(create.Headers.Location!, 0, photo);
        return Assert.Single(await AllAssetsAsync(server), a => !before.Contains(a.Id)).Id;
    }
}
