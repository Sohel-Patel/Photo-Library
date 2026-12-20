using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Tests.Auth;

public sealed class LoginEndpointTests
{
    [Fact]
    public async Task Login_with_the_right_password_returns_tokens()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await server.LoginAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.False(string.IsNullOrEmpty(tokens!.AccessToken));
        Assert.False(string.IsNullOrEmpty(tokens.RefreshToken));
        var now = server.Clock.GetUtcNow();
        Assert.Equal(now.AddMinutes(15), tokens.AccessTokenExpiresUtc);   // Auth:AccessTokenMinutes
        Assert.Equal(now.AddDays(90), tokens.RefreshTokenExpiresUtc);     // Auth:RefreshTokenDays
    }

    [Fact]
    public async Task Login_creates_a_device_with_the_given_name()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        await server.LoginAdminOkAsync(deviceName: "  Pixel 8  ");
        await server.LoginAdminOkAsync(deviceName: "Chrome on PC");

        var names = await server.WithDatabaseAsync((db, _) => db.Devices.Select(d => d.Name).OrderBy(n => n).ToListAsync());
        Assert.Equal(["Chrome on PC", "Pixel 8"], names); // spaces around the name are removed
    }

    [Fact]
    public async Task Login_with_a_wrong_password_returns_401()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await server.LoginAsync(password: "wrong password");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_with_an_unknown_user_returns_401()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await server.LoginAsync(userName: "nobody");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_user_give_the_same_answer()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var wrongPassword = await (await server.LoginAsync(password: "wrong password")).Content.ReadAsStringAsync();
        var unknownUser = await (await server.LoginAsync(userName: "nobody")).Content.ReadAsStringAsync();

        // An attacker must not be able to find out which user names exist.
        Assert.Equal(wrongPassword, unknownUser);
    }

    [Fact]
    public async Task Login_does_not_care_about_upper_or_lower_case_in_the_user_name()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync(userName: "Alice");

        var response = await server.LoginAsync(userName: "alice");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Login_without_a_device_name_is_rejected()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await server.LoginAsync(deviceName: "");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Account_is_locked_after_too_many_wrong_passwords()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        for (var i = 0; i < 5; i++) // Auth:MaxFailedLogins
        {
            await server.LoginAsync(password: "wrong password");
        }
        var response = await server.LoginAsync(); // now even the right password does not work

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Note: Identity checks the lockout with the real system clock, not our fake clock.
    // So these two tests look at the saved lockout end time instead of moving the clock.

    [Fact]
    public async Task Lockout_lasts_the_configured_time()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        for (var i = 0; i < 5; i++)
        {
            await server.LoginAsync(password: "wrong password");
        }

        var lockoutEnd = await server.WithDatabaseAsync(async (_, services) =>
            (await services.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(ApiTestServer.AdminName))!.LockoutEnd);
        var expected = DateTimeOffset.UtcNow.AddMinutes(15); // Auth:LockoutMinutes
        Assert.NotNull(lockoutEnd);
        Assert.InRange(lockoutEnd.Value, expected.AddMinutes(-1), expected.AddMinutes(1));
    }

    [Fact]
    public async Task Locked_account_can_log_in_again_when_the_lockout_has_ended()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();
        for (var i = 0; i < 5; i++)
        {
            await server.LoginAsync(password: "wrong password");
        }

        // Pretend the 15 minutes have passed: move the lockout end into the past.
        await server.WithDatabaseAsync(async (_, services) =>
        {
            var users = services.GetRequiredService<UserManager<AppUser>>();
            var user = await users.FindByNameAsync(ApiTestServer.AdminName);
            return await users.SetLockoutEndDateAsync(user!, DateTimeOffset.UtcNow.AddSeconds(-1));
        });
        var response = await server.LoginAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_good_login_resets_the_count_of_wrong_passwords()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        for (var i = 0; i < 4; i++)
        {
            await server.LoginAsync(password: "wrong password");
        }
        await server.LoginAdminOkAsync(); // the count goes back to 0
        for (var i = 0; i < 4; i++)
        {
            await server.LoginAsync(password: "wrong password");
        }
        var response = await server.LoginAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // only 4 in a row: not locked
    }
}
