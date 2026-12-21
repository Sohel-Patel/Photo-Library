using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Family;

/// <summary>
/// Task 4.6e: what the admin's users page can do. The page calls these endpoints; they call <c>UserAdminService</c> and
/// <c>AccountStateService</c>. The admin sees only numbers and account data, and only members can be changed.
/// </summary>
public sealed class UserAdminTests
{
    private const string NewPassword = "a brand new password";

    private static async Task<List<AdminUserItem>> ListAsync(FamilyWorld family)
    {
        var response = await family.SendAsync(HttpMethod.Get, "/api/v1/admin/users", family.Admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<AdminUserItem>>())!;
    }

    private static async Task<AdminUserItem> RowAsync(FamilyWorld family, string name) =>
        (await ListAsync(family)).Single(u => u.UserName == name);

    private static Task<HttpResponseMessage> AdminAsync(FamilyWorld family, HttpMethod method, Guid userId, string action, object? body = null) =>
        family.SendAsync(method, $"/api/v1/admin/users/{userId:D}{action}", family.Admin, body);

    // ----- The list -----

    [Fact]
    public async Task UserList_Counts_AreRight()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.Server.AddAssetAsync(family.MemberId, "aa01", sizeBytes: 1000, type: PhotoLibrary.Core.Assets.AssetType.Photo);
        await family.Server.AddAssetAsync(family.MemberId, "aa02", sizeBytes: 5000, type: PhotoLibrary.Core.Assets.AssetType.Video);
        await family.Server.AddAssetAsync(family.MemberId, "aa03", sizeBytes: 300, inTrash: true);

        var member = await RowAsync(family, ApiTestServer.MemberName);
        var other = await RowAsync(family, FamilyWorld.OtherName);

        Assert.Equal(1 + 1, member.PhotoCount); // the real test photo of FamilyWorld and aa01
        Assert.Equal(1, member.VideoCount);
        Assert.Equal(1, member.TrashCount);
        Assert.Equal(1, other.PhotoCount); // the other member's own photo is not in this row
        Assert.Equal(0, other.VideoCount);
        Assert.True(member.UsedBytes >= 1000 + 5000 + 300); // the trash counts, like the quota
        Assert.Equal(Roles.User, member.Role);
        Assert.True(member.Enabled);
    }

    [Fact]
    public async Task UserList_AdminRow_HasZerosAndNoActions()
    {
        await using var family = await FamilyWorld.StartAsync();
        var adminId = await family.Server.GetUserIdAsync(ApiTestServer.AdminName);
        await family.Server.AddAssetAsync(adminId, "ad01", sizeBytes: 777); // old data of a 0.1.0 database: the admin still shows zeros

        var admin = await RowAsync(family, ApiTestServer.AdminName);

        Assert.Equal(Roles.Admin, admin.Role);
        Assert.Equal((0, 0, 0, 0L), (admin.PhotoCount, admin.VideoCount, admin.TrashCount, admin.UsedBytes));
        Assert.Null(admin.QuotaBytes);
        Assert.False(admin.CanDelete);
        Assert.False(string.IsNullOrEmpty(admin.CannotDeleteReason));
        Assert.Equal(Roles.Admin, (await ListAsync(family))[0].Role); // the admin is listed first
    }

    [Fact]
    public async Task UserList_LastSeen_IsTheNewestPhone()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.Server.LoginOkAsync("Second phone");
        var older = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var newer = new DateTime(2026, 12, 18, 20, 30, 0, DateTimeKind.Utc);
        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            var devices = await db.Devices.Where(d => d.UserId == family.MemberId).OrderBy(d => d.CreatedAtUtc).ToListAsync();
            Assert.True(devices.Count >= 2);
            devices[0].LastSeenUtc = older;
            devices[1].LastSeenUtc = newer;
            return await db.SaveChangesAsync();
        });

        var member = await RowAsync(family, ApiTestServer.MemberName);

        Assert.Equal(new DateTimeOffset(newer), member.LastSeenUtc);
    }

    [Fact]
    public async Task UserList_LastSeen_IsEmpty_WhenNeverSeen()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.Server.WithDatabaseAsync((db, _) => db.Devices.ExecuteDeleteAsync()); // no device at all

        Assert.Null((await RowAsync(family, ApiTestServer.MemberName)).LastSeenUtc);
    }

    [Fact]
    public async Task UserList_PhoneCount_DoesNotCountBrowserLogins()
    {
        await using var family = await FamilyWorld.StartAsync();
        var phonesBefore = (await RowAsync(family, ApiTestServer.MemberName)).PhoneCount;
        await family.Server.LoginOkAsync("Web: Chrome on Windows");
        await family.Server.LoginOkAsync("Web browser");
        Assert.Equal(phonesBefore, (await RowAsync(family, ApiTestServer.MemberName)).PhoneCount); // two browsers: no new phone
        await family.Server.LoginOkAsync("Pixel 9");

        Assert.Equal(phonesBefore + 1, (await RowAsync(family, ApiTestServer.MemberName)).PhoneCount); // only the phone-app login adds one
        Assert.NotNull((await RowAsync(family, ApiTestServer.MemberName)).LastSeenUtc); // "last seen" still counts every login
    }

    [Fact]
    public async Task UserList_PhoneCount_SkipsRevokedAndExpired()
    {
        await using var family = await FamilyWorld.StartAsync();
        var second = await family.Server.LoginOkAsync("Second phone");
        var third = await family.Server.LoginOkAsync("Third phone");
        await family.Server.LoginOkAsync("Fourth phone");
        Assert.Equal(4, (await RowAsync(family, ApiTestServer.MemberName)).PhoneCount);

        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            var tokens = await db.RefreshTokens
                .Join(db.Devices.Where(d => d.UserId == family.MemberId), t => t.DeviceId, d => d.Id, (t, d) => new { t, d.Name })
                .ToListAsync();
            tokens.Single(x => x.Name == "Second phone").t.RevokedUtc = DateTime.UtcNow; // logged out
            tokens.Single(x => x.Name == "Third phone").t.ExpiresUtc = DateTime.UtcNow.AddDays(-1); // too old
            return await db.SaveChangesAsync();
        });

        Assert.Equal(2, (await RowAsync(family, ApiTestServer.MemberName)).PhoneCount);
        Assert.NotNull(second);
        Assert.NotNull(third);
    }

    [Fact]
    public async Task Overview_HasOnlyNumbers()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.Server.AddAssetAsync(family.MemberId, "ov01", sizeBytes: 4096);

        var response = await family.SendAsync(HttpMethod.Get, "/api/v1/admin/overview", family.Admin);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var overview = (await response.Content.ReadFromJsonAsync<AdminOverviewResponse>())!;
        Assert.True(overview.DiskFreeBytes > 0);
        Assert.True(overview.TotalUsedBytes >= 4096);
        Assert.Equal(3, overview.AccountCount); // admin, member, other
    }

    // ----- Who may call it -----

    [Fact]
    public async Task MemberAndVisitor_CannotUseTheUsersEndpoints()
    {
        await using var family = await FamilyWorld.StartAsync();
        var id = family.OtherId;

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, "/api/v1/admin/users"),
            (HttpMethod.Get, "/api/v1/admin/overview"),
            (HttpMethod.Put, $"/api/v1/admin/users/{id:D}/quota"),
            (HttpMethod.Post, $"/api/v1/admin/users/{id:D}/disable"),
            (HttpMethod.Post, $"/api/v1/admin/users/{id:D}/enable"),
            (HttpMethod.Post, $"/api/v1/admin/users/{id:D}/password"),
            (HttpMethod.Post, $"/api/v1/admin/users/{id:D}/sign-out"),
            (HttpMethod.Delete, $"/api/v1/admin/users/{id:D}"),
        })
        {
            var body = method == HttpMethod.Get || method == HttpMethod.Delete ? null : (object)new { quotaBytes = 5, newPassword = NewPassword };
            Assert.Equal(HttpStatusCode.Forbidden, (await family.SendAsync(method, path, family.Member, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await family.SendAsync(method, path, null, body)).StatusCode);
        }

        // Nothing changed.
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(FamilyWorld.OtherName, FamilyWorld.OtherPassword)).StatusCode);
    }

    // ----- The admin never changes its own account here -----

    [Fact]
    public async Task Admin_CannotDeleteOrDisableItself()
    {
        await using var family = await FamilyWorld.StartAsync();
        var adminId = await family.Server.GetUserIdAsync(ApiTestServer.AdminName);

        Assert.Equal(HttpStatusCode.NotFound, (await AdminAsync(family, HttpMethod.Delete, adminId, "")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AdminAsync(family, HttpMethod.Post, adminId, "/disable")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AdminAsync(family, HttpMethod.Post, adminId, "/sign-out")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AdminAsync(family, HttpMethod.Post, adminId, "/password", new { newPassword = NewPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AdminAsync(family, HttpMethod.Put, adminId, "/quota", new { quotaBytes = 10 })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(family.Admin.AccessToken)).StatusCode); // still logged in
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.AdminName, ApiTestServer.AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task UnknownAccount_Gets404()
    {
        await using var family = await FamilyWorld.StartAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await AdminAsync(family, HttpMethod.Delete, Guid.NewGuid(), "")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AdminAsync(family, HttpMethod.Post, Guid.NewGuid(), "/enable")).StatusCode);
    }

    // ----- Quota -----

    [Fact]
    public async Task Quota_CanBeSet_AndTheMemberSeesIt()
    {
        await using var family = await FamilyWorld.StartAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await AdminAsync(family, HttpMethod.Put, family.MemberId, "/quota", new { quotaBytes = 5_000_000_000L })).StatusCode);

        Assert.Equal(5_000_000_000L, (await RowAsync(family, ApiTestServer.MemberName)).QuotaBytes);
        var status = await (await family.SendAsync(HttpMethod.Get, "/api/v1/server/status", family.Member)).Content.ReadFromJsonAsync<ServerStatusResponse>();
        Assert.Equal(5_000_000_000L, status!.UserQuotaBytes);
    }

    [Fact]
    public async Task Quota_Removed_MeansNoLimit()
    {
        await using var family = await FamilyWorld.StartAsync();
        await AdminAsync(family, HttpMethod.Put, family.MemberId, "/quota", new { quotaBytes = 5_000_000_000L });

        Assert.Equal(HttpStatusCode.NoContent, (await AdminAsync(family, HttpMethod.Put, family.MemberId, "/quota", new { quotaBytes = (long?)null })).StatusCode);

        Assert.Null((await RowAsync(family, ApiTestServer.MemberName)).QuotaBytes);
        var status = await (await family.SendAsync(HttpMethod.Get, "/api/v1/server/status", family.Member)).Content.ReadFromJsonAsync<ServerStatusResponse>();
        Assert.Null(status!.UserQuotaBytes);
    }

    [Fact]
    public async Task Quota_BelowUsed_StopsUploadsButDeletesNothing()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.Server.AddAssetAsync(family.MemberId, "qu01", sizeBytes: 50_000);
        var before = await RowAsync(family, ApiTestServer.MemberName);

        Assert.Equal(HttpStatusCode.NoContent, (await AdminAsync(family, HttpMethod.Put, family.MemberId, "/quota", new { quotaBytes = 100 })).StatusCode);

        var status = await (await family.SendAsync(HttpMethod.Get, "/api/v1/server/status", family.Member)).Content.ReadFromJsonAsync<ServerStatusResponse>();
        Assert.False(status!.UploadsAccepted); // new uploads stop with the usual quota words
        Assert.False(string.IsNullOrWhiteSpace(status.Reason));
        var after = await RowAsync(family, ApiTestServer.MemberName);
        Assert.Equal((before.PhotoCount, before.VideoCount, before.TrashCount, before.UsedBytes), (after.PhotoCount, after.VideoCount, after.TrashCount, after.UsedBytes));
    }

    [Fact]
    public async Task Quota_ZeroOrNegative_IsRefused()
    {
        await using var family = await FamilyWorld.StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await AdminAsync(family, HttpMethod.Put, family.MemberId, "/quota", new { quotaBytes = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AdminAsync(family, HttpMethod.Put, family.MemberId, "/quota", new { quotaBytes = -5 })).StatusCode);
        Assert.Null((await RowAsync(family, ApiTestServer.MemberName)).QuotaBytes);
    }

    // ----- Turn off, on, sign out -----

    [Fact]
    public async Task TurnOff_StopsTheMemberAtOnce_AndTurnOnLetsThemLogInAgain()
    {
        await using var family = await FamilyWorld.StartAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await AdminAsync(family, HttpMethod.Post, family.MemberId, "/disable")).StatusCode);

        Assert.False((await RowAsync(family, ApiTestServer.MemberName)).Enabled);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.GetMeAsync(family.Member.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(family.Other.AccessToken)).StatusCode); // another member is not touched

        Assert.Equal(HttpStatusCode.NoContent, (await AdminAsync(family, HttpMethod.Post, family.MemberId, "/enable")).StatusCode);
        Assert.True((await RowAsync(family, ApiTestServer.MemberName)).Enabled);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode);
    }

    [Fact]
    public async Task SignOut_SaysHowManyPhones_AndEndsThem()
    {
        await using var family = await FamilyWorld.StartAsync();
        var second = await family.Server.LoginOkAsync("Second phone");

        var response = await AdminAsync(family, HttpMethod.Post, family.MemberId, "/sign-out");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await response.Content.ReadFromJsonAsync<SignOutResponse>())!.PhonesSignedOut);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.RefreshAsync(second.RefreshToken)).StatusCode);
        Assert.Equal(0, (await RowAsync(family, ApiTestServer.MemberName)).PhoneCount);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode); // the password still works
    }

    // ----- Reset password -----

    [Fact]
    public async Task ResetPassword_OldPasswordStops_NewWorks_PhonesSignedOut()
    {
        await using var family = await FamilyWorld.StartAsync();

        var response = await AdminAsync(family, HttpMethod.Post, family.MemberId, "/password", new { newPassword = NewPassword });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.MemberName, NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.RefreshAsync(family.Member.RefreshToken)).StatusCode); // the old phone is signed out
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.GetMeAsync(family.Member.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(FamilyWorld.OtherName, FamilyWorld.OtherPassword)).StatusCode); // another member: untouched
    }

    [Fact]
    public async Task ResetPassword_TooShort_IsRefused_AndNothingChanges()
    {
        await using var family = await FamilyWorld.StartAsync();

        var response = await AdminAsync(family, HttpMethod.Post, family.MemberId, "/password", new { newPassword = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("newPassword", out _));
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(family.Member.AccessToken)).StatusCode); // the phone was not signed out
    }

    [Fact]
    public async Task ResetPassword_ClearsLockout()
    {
        await using var family = await FamilyWorld.StartAsync(new Dictionary<string, string?> { ["Auth:MaxFailedLogins"] = "3", ["Auth:LoginAttemptsPerMinute"] = "1000" });
        for (var i = 0; i < 3; i++)
        {
            await family.Server.LoginAsync(ApiTestServer.MemberName, "wrong password here");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode); // locked

        Assert.Equal(HttpStatusCode.NoContent, (await AdminAsync(family, HttpMethod.Post, family.MemberId, "/password", new { newPassword = NewPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.MemberName, NewPassword)).StatusCode);
    }

    // ----- Delete -----

    [Fact]
    public async Task Delete_IsBlocked_WhileTheMemberHasPhotos()
    {
        await using var family = await FamilyWorld.StartAsync();

        var response = await AdminAsync(family, HttpMethod.Delete, family.MemberId, "");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var title = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString();
        Assert.Contains("still has 1 photos and videos (0 in the trash)", title, StringComparison.Ordinal);
        Assert.Contains("Turn it off instead", title, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode); // still there
        var row = await RowAsync(family, ApiTestServer.MemberName);
        Assert.False(row.CanDelete);
        Assert.Equal(title, row.CannotDeleteReason);
    }

    [Fact]
    public async Task Delete_IsBlocked_WhileTheTrashIsNotEmpty()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{family.MemberPhotoId}", family.Member); // the only photo goes to the trash

        var response = await AdminAsync(family, HttpMethod.Delete, family.MemberId, "");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("(1 in the trash)", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_IsBlocked_WhileDeletingForeverIsNotFinished()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{family.MemberPhotoId}", family.Member);
        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            var asset = await db.Assets.SingleAsync(a => a.Id == family.MemberPhotoId);
            asset.PurgeRequestedAtUtc = DateTime.UtcNow; // "delete forever has begun" and the row is still there
            return await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.Conflict, (await AdminAsync(family, HttpMethod.Delete, family.MemberId, "")).StatusCode);
    }

    [Fact]
    public async Task Delete_EmptyMember_RemovesEverything_AndAnEmptyFolder()
    {
        await using var family = await FamilyWorld.StartAsync();
        var id = family.OtherId;
        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            db.Assets.RemoveRange(db.Assets.Where(a => a.OwnerId == id)); // the member has no item any more
            db.DeletedFingerprints.Add(new DeletedFingerprint { OwnerId = id, Sha256 = new string('a', 64), DeletedAtUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var root = family.Server.StorageRoot;
        var folder = Path.Combine(root, "library", FamilyWorld.OtherName, "2026", "12");
        File.Delete(Path.Combine(root, "library", FamilyWorld.OtherName, "2026", "12", "OtherHoliday.jpg")); // the member's real photo file goes: only empty folders stay
        Directory.CreateDirectory(folder); // an empty library folder with empty year and month folders
        var uploads = Path.Combine(root, "uploads", "tmp");
        Directory.CreateDirectory(uploads);
        var theirUpload = Path.Combine(uploads, $"{id:N}-{new string('a', 32)}");
        var theirInfo = theirUpload + ".info";
        var memberUpload = Path.Combine(uploads, $"{family.MemberId:N}-{new string('b', 32)}");
        await File.WriteAllTextAsync(theirUpload, "half a file");
        await File.WriteAllTextAsync(theirInfo, "{}");
        await File.WriteAllTextAsync(memberUpload, "someone else's half file");

        var response = await AdminAsync(family, HttpMethod.Delete, id, "");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.DoesNotContain(await ListAsync(family), u => u.Id == id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.LoginAsync(FamilyWorld.OtherName, FamilyWorld.OtherPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.GetMeAsync(family.Other.AccessToken)).StatusCode); // its tokens stop at once
        Assert.False(Directory.Exists(Path.Combine(root, "library", FamilyWorld.OtherName)));
        Assert.False(File.Exists(theirUpload));
        Assert.False(File.Exists(theirInfo));
        Assert.True(File.Exists(memberUpload)); // an upload of another member stays
        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            Assert.Equal(0, await db.Devices.CountAsync(d => d.UserId == id));
            Assert.Equal(0, await db.DeletedFingerprints.CountAsync(f => f.OwnerId == id));
            Assert.Equal(0, await db.PairingCodes.CountAsync(c => c.UserId == id));
            return 0;
        });
    }

    [Fact]
    public async Task Delete_LeavesAFolderThatStillHasFiles()
    {
        await using var family = await FamilyWorld.StartAsync();
        var id = family.OtherId;
        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            db.Assets.RemoveRange(db.Assets.Where(a => a.OwnerId == id));
            return await db.SaveChangesAsync();
        });
        var folder = Path.Combine(family.Server.StorageRoot, "library", FamilyWorld.OtherName, "2026", "12");
        Directory.CreateDirectory(folder);
        var stray = Path.Combine(folder, "stray.jpg");
        await File.WriteAllTextAsync(stray, "a file no row knows");

        Assert.Equal(HttpStatusCode.NoContent, (await AdminAsync(family, HttpMethod.Delete, id, "")).StatusCode);

        Assert.True(File.Exists(stray)); // never delete a file
    }

    [Fact]
    public async Task Delete_KeepsTheInviteRow_ButForgetsTheMember()
    {
        await using var family = await FamilyWorld.StartAsync();
        var id = family.OtherId;
        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            db.Assets.RemoveRange(db.Assets.Where(a => a.OwnerId == id));
            db.Invites.Add(new Invite
            {
                Id = Guid.NewGuid(), CreatedByUserId = Guid.NewGuid(), CodeHash = new string('c', 64), Label = "Other",
                CreatedAtUtc = DateTime.UtcNow, ExpiresAtUtc = DateTime.UtcNow.AddHours(1), UsedAtUtc = DateTime.UtcNow, UsedByUserId = id,
            });
            return await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.NoContent, (await AdminAsync(family, HttpMethod.Delete, id, "")).StatusCode);

        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            var invite = await db.Invites.SingleAsync(i => i.Label == "Other");
            Assert.Null(invite.UsedByUserId);
            return 0;
        });
    }

    // ----- The log -----

    [Fact]
    public async Task EveryAdminAction_IsLogged_WithoutPasswords()
    {
        await using var family = await FamilyWorld.StartAsync();
        const string secret = "the very secret new password";
        await AdminAsync(family, HttpMethod.Put, family.MemberId, "/quota", new { quotaBytes = 7_000_000_000L });
        await AdminAsync(family, HttpMethod.Post, family.MemberId, "/disable");
        await AdminAsync(family, HttpMethod.Post, family.MemberId, "/enable");
        await AdminAsync(family, HttpMethod.Post, family.MemberId, "/password", new { newPassword = secret });
        await AdminAsync(family, HttpMethod.Post, family.MemberId, "/sign-out");
        await AdminAsync(family, HttpMethod.Delete, family.MemberId, ""); // refused: still has a photo

        var log = await family.Server.ReadLogAsync();

        Assert.Contains("Admin 'admin' set the storage limit of 'member'", log, StringComparison.Ordinal);
        Assert.Contains("Admin 'admin' turned off the account 'member'", log, StringComparison.Ordinal);
        Assert.Contains("Admin 'admin' turned on the account 'member'", log, StringComparison.Ordinal);
        Assert.Contains("Admin 'admin' reset the password of 'member'", log, StringComparison.Ordinal);
        Assert.Contains("Admin 'admin' signed 'member' out of all phones", log, StringComparison.Ordinal);
        Assert.Contains("Admin 'admin' tried to delete an account that still has", log, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, log, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiTestServer.MemberPassword, log, StringComparison.Ordinal);
    }
}
