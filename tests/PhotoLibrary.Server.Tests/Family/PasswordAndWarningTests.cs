using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Family;

/// <summary>Task 4.6d: "change my own password" (plan answer Q6) and the start-up line about an admin that owns old photos (answer Q1).</summary>
public sealed class PasswordAndWarningTests
{
    private const string NewPassword = "a brand new password";

    private static Task<HttpResponseMessage> ChangeAsync(FamilyWorld family, TokenResponse token, string current, string next) =>
        family.SendAsync(HttpMethod.Post, "/api/v1/auth/password", token, new ChangePasswordRequest { CurrentPassword = current, NewPassword = next });

    [Fact]
    public async Task ChangeOwnPassword_Works_ForAdminAndMember()
    {
        await using var family = await FamilyWorld.StartAsync();

        var admin = await ChangeAsync(family, family.Admin, ApiTestServer.AdminPassword, NewPassword);
        var member = await ChangeAsync(family, family.Member, ApiTestServer.MemberPassword, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, admin.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, member.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.LoginAsync(ApiTestServer.AdminName, ApiTestServer.AdminPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.AdminName, NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.MemberName, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task ChangeOwnPassword_WrongCurrent_IsRefused()
    {
        await using var family = await FamilyWorld.StartAsync();

        var response = await ChangeAsync(family, family.Member, "not my password", NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("currentPassword", out _));
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode); // unchanged
    }

    [Fact]
    public async Task ChangeOwnPassword_WrongCurrent_CountsTowardTheLockout()
    {
        await using var family = await FamilyWorld.StartAsync(new Dictionary<string, string?> { ["Auth:MaxFailedLogins"] = "3", ["Auth:LoginAttemptsPerMinute"] = "1000" });

        for (var i = 0; i < 3; i++)
        {
            await ChangeAsync(family, family.Member, "not my password", NewPassword);
        }

        // Locked now: even the right password is refused for a while.
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode);
    }

    [Fact]
    public async Task ChangeOwnPassword_TooShort_IsRefused()
    {
        await using var family = await FamilyWorld.StartAsync();

        var response = await ChangeAsync(family, family.Member, ApiTestServer.MemberPassword, "short");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("newPassword", out _));
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword)).StatusCode);
    }

    [Fact]
    public async Task ChangeOwnPassword_NeedsALogin()
    {
        await using var family = await FamilyWorld.StartAsync();

        var response = await ChangeAsync(family, null!, ApiTestServer.MemberPassword, NewPassword);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ChangeOwnPassword_SignsOutTheOtherPhones_NotThisOne()
    {
        await using var family = await FamilyWorld.StartAsync();
        var thisPhone = family.Member;
        var otherPhone = await family.Server.LoginOkAsync("Other phone");

        var response = await ChangeAsync(family, thisPhone, ApiTestServer.MemberPassword, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.RefreshAsync(otherPhone.RefreshToken)).StatusCode); // cannot get new tokens
        Assert.Equal(HttpStatusCode.OK, (await family.Server.RefreshAsync(thisPhone.RefreshToken)).StatusCode); // this one stays logged in
    }

    [Fact]
    public async Task ChangeOwnPassword_DoesNotTouchAnotherAccount()
    {
        await using var family = await FamilyWorld.StartAsync();

        await ChangeAsync(family, family.Member, ApiTestServer.MemberPassword, NewPassword);

        Assert.Equal(HttpStatusCode.OK, (await family.Server.RefreshAsync(family.Other.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.LoginAsync(FamilyWorld.OtherName, FamilyWorld.OtherPassword)).StatusCode);
    }

    // ----- The admin that owns old photos (a database made by 0.1.0) -----

    [Fact]
    public async Task AdminWithOldPhotos_CannotSeeThem_AndNothingIsChanged()
    {
        using var root = new PhotoLibrary.Core.Tests.TempFolder();
        Guid photoId;
        await using (var first = new ApiTestServer(root.Path))
        {
            await first.SetupAsync();
            var adminId = await first.GetUserIdAsync(ApiTestServer.AdminName);
            photoId = await first.AddAssetAsync(adminId, new string('b', 64));
        }

        await using var server = new ApiTestServer(root.Path);
        var admin = await server.LoginAdminOkAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await server.GetAsync("/api/v1/timeline/buckets", admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await server.GetAsync($"/api/v1/assets/{photoId}/original", admin.AccessToken)).StatusCode);
        // The row is still there, still the admin's, and was not touched.
        var row = await server.WithDatabaseAsync(async (db, _) => await db.Assets.AsNoTracking().SingleAsync(a => a.Id == photoId));
        Assert.Null(row.DeletedAtUtc);
        Assert.Equal(await server.GetUserIdAsync(ApiTestServer.AdminName), row.OwnerId);
    }

    [Fact]
    public async Task AdminWithOldPhotos_IsWarnedInTheLog()
    {
        using var root = new PhotoLibrary.Core.Tests.TempFolder();
        await using (var first = new ApiTestServer(root.Path))
        {
            await first.SetupAsync();
            await first.AddAssetAsync(await first.GetUserIdAsync(ApiTestServer.AdminName), new string('c', 64));
            await first.AddAssetAsync(await first.GetUserIdAsync(ApiTestServer.AdminName), new string('d', 64));
        }

        await using var server = new ApiTestServer(root.Path);
        var log = await server.ReadLogAsync();

        Assert.Matches(@"\[WRN\] The admin account owns 2 items", log);
        Assert.Contains("Nothing was changed.", log);
    }

    [Fact]
    public async Task AnAdminWithNothing_IsNotWarned()
    {
        using var root = new PhotoLibrary.Core.Tests.TempFolder();
        await using (var first = new ApiTestServer(root.Path))
        {
            await first.SetupAsync();
            await first.AddAssetAsync(await first.GetUserIdAsync(ApiTestServer.MemberName), new string('e', 64)); // a member's photo
        }

        await using var server = new ApiTestServer(root.Path);

        Assert.DoesNotContain("The admin account owns", await server.ReadLogAsync());
    }
}
