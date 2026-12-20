using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Devices;

namespace PhotoLibrary.Server.Tests.Family;

/// <summary>
/// Task 4.6d, rules 5 and 6 of the plan: an account that is turned off (or signed out of all phones) is stopped on its NEXT
/// request, also with a token or a signed link made before. The admin's pages come in 4.6e; they call the same
/// <see cref="AccountStateService"/> these tests call.
/// </summary>
public sealed class AccountStateTests
{
    private static Task<AccountStateService.Outcome> TurnOffAsync(FamilyWorld family) =>
        family.WithAccountsAsync(accounts => accounts.DisableAsync(family.MemberId, "admin", CancellationToken.None));

    [Fact]
    public async Task DisabledMember_AccessTokenStopsAtOnce()
    {
        await using var family = await FamilyWorld.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(family.Member.AccessToken)).StatusCode); // the token is good: 15 minutes left

        await TurnOffAsync(family);

        var me = await family.Server.GetMeAsync(family.Member.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        Assert.Equal(AuthReasons.AccountDisabled, await FamilyWorld.ReasonAsync(me)); // the app can say "turned off"
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.SendAsync(HttpMethod.Get, "/api/v1/timeline/buckets", family.Member)).StatusCode);
    }

    [Fact]
    public async Task DisabledMember_SignedLinkStopsAtOnce()
    {
        await using var family = await FamilyWorld.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetAsync(family.MemberUrls.Small!, accessToken: null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetAsync(family.MemberUrls.Original, accessToken: null)).StatusCode);

        await TurnOffAsync(family);

        Assert.Equal(HttpStatusCode.Forbidden, (await family.Server.GetAsync(family.MemberUrls.Small!, accessToken: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await family.Server.GetAsync(family.MemberUrls.Original, accessToken: null)).StatusCode);
    }

    [Fact]
    public async Task DisabledMember_CannotRefresh()
    {
        await using var family = await FamilyWorld.StartAsync();

        await TurnOffAsync(family);

        var response = await family.Server.RefreshAsync(family.Member.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(AuthReasons.AccountDisabled, await FamilyWorld.ReasonAsync(response));
    }

    [Fact]
    public async Task DisabledMember_RightPassword_HearsAccountIsOff()
    {
        await using var family = await FamilyWorld.StartAsync();
        await TurnOffAsync(family);
        var devicesBefore = await CountDevicesAsync(family);

        var response = await family.Server.LoginAsync(ApiTestServer.MemberName, ApiTestServer.MemberPassword);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(AuthReasons.AccountDisabled, await FamilyWorld.ReasonAsync(response));
        Assert.Equal(devicesBefore, await CountDevicesAsync(family)); // no device and no token were made
    }

    [Fact]
    public async Task DisabledMember_WrongPassword_HearsOnlyWrongPassword()
    {
        await using var family = await FamilyWorld.StartAsync();
        await TurnOffAsync(family);

        var response = await family.Server.LoginAsync(ApiTestServer.MemberName, "not the password at all");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(await FamilyWorld.ReasonAsync(response)); // nobody learns that this name exists, or that it is off
    }

    [Fact]
    public async Task DisabledMember_CannotPair()
    {
        await using var family = await FamilyWorld.StartAsync();
        var code = await PairingTestKit.MakeCodeAsync(family.Server, family.Member);

        await TurnOffAsync(family);

        var response = await PairingTestKit.PairAsync(family.Server, PairingTestKit.CodeOf(code));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task DisabledMember_CannotPair_EvenWithACodeThatWasNotCancelled()
    {
        // Belt and braces: the pairing check itself looks at the account, not only the cancelling done at turn-off.
        await using var family = await FamilyWorld.StartAsync();
        var code = await PairingTestKit.MakeCodeAsync(family.Server, family.Member);
        await family.Server.WithDatabaseAsync(async (db, _) =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == family.MemberId);
            user.DisabledAtUtc = DateTime.UtcNow; // straight in the database: no cancelling of codes
            return await db.SaveChangesAsync();
        });

        var response = await PairingTestKit.PairAsync(family.Server, PairingTestKit.CodeOf(code));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task EnabledAgain_CanLogIn()
    {
        await using var family = await FamilyWorld.StartAsync();
        await TurnOffAsync(family);

        await family.WithAccountsAsync(accounts => accounts.EnableAsync(family.MemberId, "admin", CancellationToken.None));

        var tokens = await family.Server.LoginOkAsync();
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(tokens.AccessToken)).StatusCode);
        // The phones stay signed out: what was made before the turn-off is still refused.
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.GetMeAsync(family.Member.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.RefreshAsync(family.Member.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await family.Server.GetAsync(family.MemberUrls.Original, accessToken: null)).StatusCode);
    }

    [Fact]
    public async Task TurningOff_KeepsEveryPhotoAndFile()
    {
        await using var family = await FamilyWorld.StartAsync();

        await TurnOffAsync(family);

        Assert.Equal(1, await family.Server.WithDatabaseAsync(async (db, _) => await db.Assets.CountAsync(a => a.OwnerId == family.MemberId)));
        Assert.True(File.Exists(Path.Combine(family.Server.StorageRoot, "library", "member", "2026", "12", family.MemberPhotoName)));
    }

    [Fact]
    public async Task SignOutAll_EndsEveryPhone_AndOldLinks()
    {
        await using var family = await FamilyWorld.StartAsync();
        var secondPhone = await family.Server.LoginOkAsync("Second phone");

        var phones = await family.WithAccountsAsync(accounts => accounts.SignOutAllAsync(family.MemberId, "admin", CancellationToken.None));

        Assert.Equal(2, phones);
        foreach (var old in new[] { family.Member, secondPhone })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.GetMeAsync(old.AccessToken)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.RefreshAsync(old.RefreshToken)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await family.Server.GetAsync(family.MemberUrls.Original, accessToken: null)).StatusCode);

        // Logging in again works, and the NEW links work (the old and the new link of one time block are not the same link).
        var fresh = await family.Server.LoginOkAsync();
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(fresh.AccessToken)).StatusCode);
        var newUrls = await family.LoadMemberUrlsAsync(fresh);
        Assert.NotEqual(family.MemberUrls.Original, newUrls.Original);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetAsync(newUrls.Original, accessToken: null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetAsync(newUrls.Small!, accessToken: null)).StatusCode);
    }

    [Fact]
    public async Task SignOutAll_DoesNotTouchOtherMembers()
    {
        await using var family = await FamilyWorld.StartAsync();

        await family.WithAccountsAsync(accounts => accounts.SignOutAllAsync(family.MemberId, "admin", CancellationToken.None));

        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(family.Other.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.RefreshAsync(family.Other.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(family.Admin.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task TurningOffOneMember_DoesNotTouchOtherMembers()
    {
        await using var family = await FamilyWorld.StartAsync();

        await TurnOffAsync(family);

        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(family.Other.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task TheAdmin_CannotBeTurnedOffOrSignedOut()
    {
        await using var family = await FamilyWorld.StartAsync();
        var adminId = await family.Server.GetUserIdAsync(ApiTestServer.AdminName);

        var off = await family.WithAccountsAsync(accounts => accounts.DisableAsync(adminId, "admin", CancellationToken.None));
        var signedOut = await family.WithAccountsAsync(accounts => accounts.SignOutAllAsync(adminId, "admin", CancellationToken.None));

        Assert.Equal(AccountStateService.Outcome.NotAMember, off);
        Assert.Null(signedOut);
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(family.Admin.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task ADeletedAccount_TokenStopsAtOnce()
    {
        await using var family = await FamilyWorld.StartAsync();
        var goneId = await family.Server.CreateUserAsync("gone"); // a member with no photos, so the account can be deleted
        var gone = await FamilyWorld.LoginAsync(family.Server, "gone", "another long password");
        Assert.Equal(HttpStatusCode.OK, (await family.Server.GetMeAsync(gone.AccessToken)).StatusCode);
        await family.Server.WithDatabaseAsync(async (_, services) =>
        {
            var users = services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<PhotoLibrary.Data.Entities.AppUser>>();
            return await users.DeleteAsync((await users.FindByIdAsync(goneId.ToString()))!);
        });
        await family.Server.Factory.Services.GetRequiredService<AccountGate>().RefreshAsync(goneId, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Unauthorized, (await family.Server.GetMeAsync(gone.AccessToken)).StatusCode);
    }

    // ----- The old privacy rules, now with an admin and two members present -----

    [Fact]
    public async Task Member_StillSeesOnlyOwnPhotos()
    {
        await using var family = await FamilyWorld.StartAsync();
        var month = DateTime.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

        // The other member cannot reach the member's photo by any door with a token ...
        Assert.Equal(HttpStatusCode.NotFound, (await family.SendAsync(HttpMethod.Get, $"/api/v1/assets/{family.MemberPhotoId}/original", family.Other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await family.SendAsync(HttpMethod.Get, $"/api/v1/assets/{family.MemberPhotoId}/thumbnail", family.Other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await family.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{family.MemberPhotoId}", family.Other)).StatusCode);
        // ... nor in the lists.
        var page = await (await family.SendAsync(HttpMethod.Get, $"/api/v1/assets?month={month}", family.Other)).Content.ReadFromJsonAsync<PhotoLibrary.Contracts.Assets.AssetPageResponse>();
        Assert.DoesNotContain(page!.Items, i => i.Id == family.MemberPhotoId);
        Assert.Contains(page.Items, i => i.Id == family.OtherPhotoId);
        // The member still gets the own photo.
        Assert.Equal(HttpStatusCode.OK, (await family.SendAsync(HttpMethod.Get, $"/api/v1/assets/{family.MemberPhotoId}/original", family.Member)).StatusCode);
    }

    [Fact]
    public async Task Member_CanStillPairAPhone()
    {
        await using var family = await FamilyWorld.StartAsync();

        var made = await PairingTestKit.MakeCodeAsync(family.Server, family.Member);
        var paired = await PairingTestKit.PairOkAsync(family.Server, PairingTestKit.CodeOf(made));

        Assert.Equal(ApiTestServer.MemberName, paired.UserName);
        var me = await (await family.Server.GetMeAsync(paired.Tokens.AccessToken)).Content.ReadFromJsonAsync<CurrentUserResponse>();
        Assert.Equal(Roles.User, me!.Role);
    }

    [Fact]
    public async Task Member_QuotaMessage_Unchanged()
    {
        await using var family = await FamilyWorld.StartAsync();
        await family.Server.SetQuotaAsync(family.MemberId, quotaBytes: 1);

        var status = await (await family.SendAsync(HttpMethod.Get, "/api/v1/server/status", family.Member)).Content.ReadFromJsonAsync<PhotoLibrary.Contracts.Server.ServerStatusResponse>();

        Assert.False(status!.UploadsAccepted);
        Assert.StartsWith("Your storage is full: you use", status.Reason);
        var me = await (await family.Server.GetMeAsync(family.Member.AccessToken)).Content.ReadFromJsonAsync<CurrentUserResponse>();
        Assert.Equal(1, me!.QuotaBytes); // a member's own quota is in auth/me
    }

    private static Task<int> CountDevicesAsync(FamilyWorld family) =>
        family.Server.WithDatabaseAsync(async (db, _) => await db.Devices.CountAsync());
}
