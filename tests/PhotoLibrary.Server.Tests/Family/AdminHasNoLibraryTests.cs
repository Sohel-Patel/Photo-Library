using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Uploads;

namespace PhotoLibrary.Server.Tests.Family;

/// <summary>
/// Task 4.6d, rule 1 and 2 of the plan: the admin has no library. With a valid admin token and a real asset id, every
/// endpoint that touches a library answers 403, and nothing of a member's photos is changed.
/// </summary>
public sealed class AdminHasNoLibraryTests
{
    private static readonly string ThisMonth = DateTime.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Admin_CannotListTimeline()
    {
        await using var family = await FamilyWorld.StartAsync();
        await AssertForbiddenAsync(family, HttpMethod.Get, "/api/v1/timeline/buckets");
    }

    [Fact]
    public async Task Admin_CannotListMonth()
    {
        await using var family = await FamilyWorld.StartAsync();
        await AssertForbiddenAsync(family, HttpMethod.Get, $"/api/v1/assets?month={ThisMonth}");
    }

    [Fact]
    public async Task Admin_CannotOpenThumbnail_OfAMembersPhoto()
    {
        await using var family = await FamilyWorld.StartAsync();
        await AssertForbiddenAsync(family, HttpMethod.Get, $"/api/v1/assets/{family.MemberPhotoId}/thumbnail");
    }

    [Fact]
    public async Task Admin_CannotDownloadOriginal_OfAMembersPhoto()
    {
        await using var family = await FamilyWorld.StartAsync();
        await AssertForbiddenAsync(family, HttpMethod.Get, $"/api/v1/assets/{family.MemberPhotoId}/original");
    }

    [Fact]
    public async Task Admin_CannotReadTrash()
    {
        await using var family = await FamilyWorld.StartAsync();
        await AssertForbiddenAsync(family, HttpMethod.Get, "/api/v1/trash");
    }

    [Fact]
    public async Task Admin_CannotMoveToTrash()
    {
        await using var family = await FamilyWorld.StartAsync();

        await AssertForbiddenAsync(family, HttpMethod.Delete, $"/api/v1/assets/{family.MemberPhotoId}");

        Assert.Null((await ThumbnailRow(family)).DeletedAtUtc); // the photo is still in the timeline
    }

    [Fact]
    public async Task Admin_CannotRestore()
    {
        await using var family = await FamilyWorld.StartAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await family.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{family.MemberPhotoId}", family.Member)).StatusCode);

        await AssertForbiddenAsync(family, HttpMethod.Post, $"/api/v1/assets/{family.MemberPhotoId}/restore");

        Assert.NotNull((await ThumbnailRow(family)).DeletedAtUtc); // still in the trash
    }

    [Fact]
    public async Task Admin_CannotDeleteForever()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{family.MemberPhotoId}", family.Member);

        await AssertForbiddenAsync(family, HttpMethod.Delete, $"/api/v1/trash/{family.MemberPhotoId}");

        Assert.Null((await ThumbnailRow(family)).PurgeRequestedAtUtc); // nothing was started
    }

    [Fact]
    public async Task Admin_CannotEmptyTrash()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{family.MemberPhotoId}", family.Member);

        await AssertForbiddenAsync(family, HttpMethod.Post, "/api/v1/trash/empty");

        Assert.Null((await ThumbnailRow(family)).PurgeRequestedAtUtc);
    }

    [Fact]
    public async Task Admin_CannotCheckHashes()
    {
        await using var family = await FamilyWorld.StartAsync();
        var response = await family.SendAsync(HttpMethod.Post, "/api/v1/assets/check", family.Admin, new AssetCheckRequest { Hashes = [new string('a', 64)] });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Admin_CannotStartUpload()
    {
        await using var family = await FamilyWorld.StartAsync();
        var tus = new TusTestClient(family.Server.Client, family.Admin.AccessToken);

        var response = await tus.CreateForAsync(TestImages.Jpeg(300, 200));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Admin_CannotResumeAMembersUpload()
    {
        await using var family = await FamilyWorld.StartAsync();
        var bytes = TestImages.Jpeg(900, 700);
        var created = await new TusTestClient(family.Server.Client, family.Member.AccessToken).CreateForAsync(bytes, "NewPhoto.jpg");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = created.Headers.Location!;

        var adminTus = new TusTestClient(family.Server.Client, family.Admin.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await adminTus.HeadAsync(location)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await adminTus.PatchAsync(location, 0, bytes)).StatusCode);

        // The member's upload is untouched and can still be finished.
        var memberTus = new TusTestClient(family.Server.Client, family.Member.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await memberTus.HeadAsync(location)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await memberTus.PatchAsync(location, 0, bytes)).StatusCode);
    }

    [Fact]
    public async Task Admin_CannotReadServerStatus()
    {
        await using var family = await FamilyWorld.StartAsync();
        await AssertForbiddenAsync(family, HttpMethod.Get, "/api/v1/server/status");
    }

    [Fact]
    public async Task Admin_CannotMakePairingCode()
    {
        await using var family = await FamilyWorld.StartAsync();
        await AssertForbiddenAsync(family, HttpMethod.Post, "/api/v1/devices/pairing-codes");
    }

    [Fact]
    public async Task Admin_CannotForgetDeletedFingerprints()
    {
        await using var family = await FamilyWorld.StartAsync();
        var response = await family.SendAsync(HttpMethod.Post, "/api/v1/assets/deleted/forget", family.Admin, new AssetForgetRequest { Hashes = [new string('a', 64)] });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AdminAnswers_NeverHoldFileNamesPathsIdsOrLinks()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{family.OtherPhotoId}", family.Other); // one item in a trash too

        var answers = new List<string>();
        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, "/api/v1/admin/library-report"),
            (HttpMethod.Get, "/api/v1/admin/phone-addresses"),
            (HttpMethod.Get, "/api/v1/admin/invites"),
            (HttpMethod.Get, "/api/v1/admin/users"),
            (HttpMethod.Get, "/api/v1/admin/overview"),
            (HttpMethod.Post, "/api/v1/admin/invites"),
        })
        {
            var response = await family.SendAsync(method, path, family.Admin, method == HttpMethod.Post ? new { } : null);
            Assert.True(response.IsSuccessStatusCode, $"{method} {path} gave {(int)response.StatusCode}");
            answers.Add(await response.Content.ReadAsStringAsync());
        }

        var everything = string.Join("\n", answers);
        foreach (var secret in new[]
        {
            family.MemberPhotoName, "OtherHoliday", "library/", "library\\\\",
            family.MemberPhotoId.ToString(), family.MemberPhotoId.ToString("N"),
            family.OtherPhotoId.ToString(), family.OtherPhotoId.ToString("N"),
            "/files/", "/original", "/thumbnail", "sig=",
        })
        {
            Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Admin_LoginFromPhone_Gets403_AndNoDevice()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await server.Client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest
        {
            UserName = ApiTestServer.AdminName, Password = ApiTestServer.AdminPassword, DeviceName = "Galaxy", Client = LoginClients.Phone,
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(AuthReasons.AdminNotOnPhone, await FamilyWorld.ReasonAsync(response));
        Assert.DoesNotContain("accessToken", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await server.WithDatabaseAsync(async (db, _) => await db.Devices.CountAsync()));
        Assert.Equal(0, await server.WithDatabaseAsync(async (db, _) => await db.RefreshTokens.CountAsync()));
    }

    [Fact]
    public async Task Admin_LoginFromWeb_Works()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var tokens = await FamilyWorld.LoginAsync(server, ApiTestServer.AdminName, ApiTestServer.AdminPassword, LoginClients.Web);
        var me = await (await server.GetMeAsync(tokens.AccessToken)).Content.ReadFromJsonAsync<CurrentUserResponse>();

        Assert.Equal(Roles.Admin, me!.Role);
    }

    [Fact]
    public async Task Member_LoginFromPhone_Works()
    {
        await using var family = await FamilyWorld.StartAsync();

        var tokens = await FamilyWorld.LoginAsync(family.Server, ApiTestServer.MemberName, ApiTestServer.MemberPassword, LoginClients.Phone);

        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(tokens.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task OldPhoneApp_AdminToken_StillCannotSeePhotos()
    {
        // An old app does not send "client" at all, so the server cannot tell it is a phone. The admin's token must still be useless
        // for photos: rule 1 is the real wall, the phone message is only a second one.
        await using var family = await FamilyWorld.StartAsync();
        var login = await family.Server.Client.PostAsJsonAsync("/api/v1/auth/login",
            new { userName = ApiTestServer.AdminName, password = ApiTestServer.AdminPassword, deviceName = "Old app" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var oldAppToken = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;

        Assert.Equal(HttpStatusCode.Forbidden, (await family.SendAsync(HttpMethod.Get, "/api/v1/timeline/buckets", oldAppToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await family.SendAsync(HttpMethod.Get, $"/api/v1/assets?month={ThisMonth}", oldAppToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await family.SendAsync(HttpMethod.Get, $"/api/v1/assets/{family.MemberPhotoId}/original", oldAppToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await family.SendAsync(HttpMethod.Post, "/api/v1/devices/pairing-codes", oldAppToken)).StatusCode);
    }

    [Fact]
    public async Task APairingCode_OfAnOldAdminDatabase_CannotMakeAnAdminPhoneLogin()
    {
        // A 0.1.0 database may hold a pairing code of the admin. It must not log a phone in as the admin.
        await using var family = await FamilyWorld.StartAsync();
        var adminId = await family.Server.GetUserIdAsync(ApiTestServer.AdminName);
        const string code = "AAAAAAAAAAAAAAAAAAAAAA";
        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            db.PairingCodes.Add(new PhotoLibrary.Data.Entities.PairingCode
            {
                Id = Guid.NewGuid(), UserId = adminId, CodeHash = PhotoLibrary.Core.Auth.PairingCodeGenerator.Hash(code),
                CreatedAtUtc = DateTime.UtcNow, ExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            });
            return await db.SaveChangesAsync();
        });

        var response = await Devices.PairingTestKit.PairAsync(family.Server, code);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ----- Helpers -----

    private static async Task AssertForbiddenAsync(FamilyWorld family, HttpMethod method, string path)
    {
        var response = await family.SendAsync(method, path, family.Admin);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static Task<PhotoLibrary.Data.Entities.Asset> ThumbnailRow(FamilyWorld family) =>
        family.Server.WithDatabaseAsync(async (db, _) => await db.Assets.AsNoTracking().SingleAsync(a => a.Id == family.MemberPhotoId));
}
