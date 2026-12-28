using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Server.Tests.Database;
using static PhotoLibrary.Server.Tests.Auth.Recovery.RecoveryTestKit;

namespace PhotoLibrary.Server.Tests.Auth.Recovery;

/// <summary>Task 4.10: the admin's recovery code on the server (setup, the admin page's requests, "Forgot password?").</summary>
public class RecoveryCodeTests
{
    [Fact]
    public async Task Setup_GivesTheFirstRecoveryCode_AndStoresOnlyItsHash()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);

        var stored = await server.WithDatabaseAsync((db, _) => db.Users.AsNoTracking().SingleAsync());
        Assert.Equal(RecoveryCode.Hash(code), stored.RecoveryCodeHash);
        Assert.NotNull(stored.RecoveryCodeCreatedAtUtc);

        var files = await DatabaseFiles.ReadAllAsync(Path.Combine(server.StorageRoot, "data"));
        foreach (var text in files.Values)
        {
            Assert.DoesNotContain(code, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(RecoveryCode.Normalise(code)!, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task RightCodeAndUserName_SetTheNewPassword_AndGiveANewCode()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);

        var newCode = await RecoverOkAsync(server, code);

        Assert.NotEqual(code, newCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.LoginAsync()).StatusCode); // the old password is gone
        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync(password: NewPassword)).StatusCode);
        var stored = await server.WithDatabaseAsync((db, _) => db.Users.AsNoTracking().SingleAsync());
        Assert.Equal(RecoveryCode.Hash(newCode), stored.RecoveryCodeHash);
    }

    [Fact]
    public async Task UsedCode_DoesNotWorkASecondTime()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);
        var newCode = await RecoverOkAsync(server, code);

        var again = await RecoverAsync(server, code, newPassword: "yet another password");

        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal(RecoveryTexts.NotRight, await TitleAsync(again));
        Assert.Equal(HttpStatusCode.OK, (await RecoverAsync(server, newCode, newPassword: "yet another password")).StatusCode);
    }

    [Fact]
    public async Task WrongCode_UnknownUser_AndMemberName_GiveTheSameAnswer()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);
        await server.EnsureMemberAsync();

        var answers = new[]
        {
            await RecoverAsync(server, RecoveryCode.Create()), // wrong code
            await RecoverAsync(server, code, userName: "nobody"), // unknown user name
            await RecoverAsync(server, code, userName: ApiTestServer.MemberName), // a member has no code
            await RecoverAsync(server, "not a code at all"),
        };

        foreach (var answer in answers)
        {
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            Assert.Equal(RecoveryTexts.NotRight, await TitleAsync(answer));
        }

        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync()).StatusCode); // nothing changed
    }

    [Fact]
    public async Task TooShortNewPassword_IsRefused_AndTheCodeStillWorks()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);

        var refused = await RecoverAsync(server, code, newPassword: "short");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var problem = await refused.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("newPassword", problem!.Errors.Keys);
        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync()).StatusCode); // the old password still works
        await RecoverOkAsync(server, code); // and the code was not used up
    }

    [Fact]
    public async Task TooShortNewPassword_ForAnUnknownUser_GetsTheSameFieldError()
    {
        // The password rule is judged before the user name, so a short password tells nobody which names exist.
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);

        var known = await RecoverAsync(server, code, newPassword: "short");
        var unknown = await RecoverAsync(server, code, userName: "nobody", newPassword: "short");

        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FiveWrongCodes_LockTheRecoveryForFifteenMinutes_ButNotTheLogin()
    {
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?> { ["Auth:RecoveryAttemptsPerMinute"] = "100" });
        var code = await SetupAsync(server);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await RecoverAsync(server, RecoveryCode.Create())).StatusCode);
        }

        var locked = await RecoverAsync(server, code); // the right code, but the recovery is locked
        Assert.Equal(HttpStatusCode.BadRequest, locked.StatusCode);
        Assert.Equal(RecoveryTexts.NotRight, await TitleAsync(locked));
        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync()).StatusCode); // the login is not locked

        server.Clock.Advance(TimeSpan.FromMinutes(15));
        await RecoverOkAsync(server, code);
    }

    [Fact]
    public async Task RecoveryWorks_WhenTheLoginIsLockedByWrongPasswords()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);
        for (var i = 0; i < 5; i++)
        {
            await server.LoginAsync(password: "wrong password!");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.LoginAsync()).StatusCode); // locked now

        await RecoverOkAsync(server, code);

        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync(password: NewPassword)).StatusCode); // the lockout was cleared
    }

    [Fact]
    public async Task TooManyTriesFromOneAddress_Get429WithRetryAfter()
    {
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?> { ["Auth:RecoveryAttemptsPerMinute"] = "2" });
        await SetupAsync(server);

        await RecoverAsync(server, RecoveryCode.Create());
        await RecoverAsync(server, RecoveryCode.Create());
        var third = await RecoverAsync(server, RecoveryCode.Create());

        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.NotNull(third.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, (await server.LoginAsync()).StatusCode); // the login has its own counter
    }

    [Fact]
    public async Task AfterRecovery_OldAdminTokensAndRefreshTokens_AreRefused()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);
        var admin = await server.LoginAdminOkAsync();
        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(admin.AccessToken)).StatusCode);

        await RecoverOkAsync(server, code);

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.GetMeAsync(admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.RefreshAsync(admin.RefreshToken)).StatusCode);
        var fresh = await server.LoginAdminAsync(NewPassword);
        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(fresh.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task AfterRecovery_MembersStayLoggedIn_AndNothingElseChanged()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);
        var memberId = await server.EnsureMemberAsync();
        var member = await server.LoginOkAsync();
        await server.AddAssetAsync(memberId, new string('a', 64));
        var before = await CountsAsync(server, memberId);

        await RecoverOkAsync(server, code);

        Assert.Equal(before, await CountsAsync(server, memberId));
        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(member.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(member.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task MakeNewCode_NeedsTheCurrentPassword_AndTheOldCodeStopsWorking()
    {
        await using var server = new ApiTestServer();
        var oldCode = await SetupAsync(server);
        var admin = await server.LoginAdminOkAsync();

        var wrong = await MakeCodeAsync(server, admin, "not my password");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("currentPassword", (await wrong.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Keys);

        var made = await MakeCodeAsync(server, admin, ApiTestServer.AdminPassword);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        var newCode = (await made.Content.ReadFromJsonAsync<PhotoLibrary.Contracts.Admin.Recovery.MakeRecoveryCodeResponse>())!.Code;

        Assert.Equal(HttpStatusCode.BadRequest, (await RecoverAsync(server, oldCode)).StatusCode);
        await RecoverOkAsync(server, newCode);
    }

    [Fact]
    public async Task WrongPasswordForANewCode_CountsTowardTheLoginLockout()
    {
        await using var server = new ApiTestServer();
        await SetupAsync(server);
        var admin = await server.LoginAdminOkAsync();

        for (var i = 0; i < 5; i++)
        {
            await MakeCodeAsync(server, admin, "not my password");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.LoginAsync()).StatusCode); // locked like after wrong logins
    }

    [Fact]
    public async Task Status_SaysWhetherThereIsACode_AndNeverGivesIt()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);
        var admin = await server.LoginAdminOkAsync();

        var status = await StatusAsync(server, admin);
        Assert.True(status.HasCode);
        Assert.NotNull(status.CreatedAtUtc);
        var raw = await (await server.GetAsync("/api/v1/admin/recovery-code", admin.AccessToken)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(RecoveryCode.Normalise(code)!, raw.Replace("-", ""), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(RecoveryCode.Hash(code)!, raw, StringComparison.OrdinalIgnoreCase);

        await server.WithDatabaseAsync(async (db, _) =>
            await db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.RecoveryCodeHash, (string?)null)));
        Assert.False((await StatusAsync(server, admin)).HasCode);
    }

    [Fact]
    public async Task MemberCannotMakeOrReadARecoveryCode()
    {
        await using var server = new ApiTestServer();
        await SetupAsync(server);
        await server.EnsureMemberAsync();
        var member = await server.LoginOkAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await server.GetAsync("/api/v1/admin/recovery-code", member.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MakeCodeAsync(server, member, ApiTestServer.MemberPassword)).StatusCode);
    }

    [Fact]
    public async Task RecoveryCode_IsNeverInTheLog()
    {
        await using var server = new ApiTestServer();
        var code = await SetupAsync(server);
        await RecoverAsync(server, RecoveryCode.Create());
        var newCode = await RecoverOkAsync(server, code);
        var admin = await server.LoginAdminAsync(NewPassword);
        var made = await MakeCodeAsync(server, admin, NewPassword);
        var third = (await made.Content.ReadFromJsonAsync<PhotoLibrary.Contracts.Admin.Recovery.MakeRecoveryCodeResponse>())!.Code;

        var log = await server.ReadLogAsync();

        Assert.Contains("was set with the recovery code", log);
        Assert.Contains("made a new recovery code", log);
        foreach (var secret in new[] { code, newCode, third })
        {
            Assert.DoesNotContain(RecoveryCode.Normalise(secret)!, log.Replace("-", ""), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(RecoveryCode.Hash(secret)!, log, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(NewPassword, log);
    }

    /// <summary>Everything a recovery must not change: the number of rows of each table, the member's password hash, the settings.</summary>
    private static Task<string> CountsAsync(ApiTestServer server, Guid memberId) =>
        server.WithDatabaseAsync(async (db, _) =>
        {
            var member = await db.Users.AsNoTracking().SingleAsync(u => u.Id == memberId);
            var settings = string.Join(";", await db.ServerSettings.AsNoTracking().OrderBy(s => s.Key).Select(s => s.Key + "=" + s.Value).ToListAsync());
            return string.Join("|",
                await db.Users.CountAsync(),
                await db.Assets.CountAsync(),
                await db.Devices.CountAsync(),
                await db.Invites.CountAsync(),
                await db.PairingCodes.CountAsync(),
                await db.DeletedFingerprints.CountAsync(),
                member.PasswordHash,
                member.SignedOutAtUtc,
                settings);
        });
}
