using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Tests.Auth;

public sealed class RefreshTokenTests
{
    [Fact]
    public async Task Refresh_with_a_valid_token_returns_new_tokens()
    {
        await using var server = new ApiTestServer();
        var first = await server.SetupAndLoginAdminAsync();
        server.Clock.Advance(TimeSpan.FromMinutes(20)); // the access token has expired

        var response = await server.RefreshAsync(first.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.NotEqual(first.RefreshToken, second!.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(second.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task Refresh_keeps_the_same_device()
    {
        await using var server = new ApiTestServer();
        var first = await server.SetupAndLoginAdminAsync();

        var second = await (await server.RefreshAsync(first.RefreshToken)).Content.ReadFromJsonAsync<TokenResponse>();

        var me = await (await server.GetMeAsync(second!.AccessToken)).Content.ReadFromJsonAsync<CurrentUserResponse>();
        var deviceIds = await server.WithDatabaseAsync((db, _) => db.Devices.Select(d => d.Id).ToListAsync());
        Assert.Equal(deviceIds.Single(), me!.DeviceId); // no new device was made
    }

    [Fact]
    public async Task Old_refresh_token_cannot_be_used_again()
    {
        await using var server = new ApiTestServer();
        var first = await server.SetupAndLoginAdminAsync();
        await server.RefreshAsync(first.RefreshToken);

        var response = await server.RefreshAsync(first.RefreshToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Reusing_an_old_refresh_token_logs_out_the_whole_device()
    {
        await using var server = new ApiTestServer();
        var first = await server.SetupAndLoginAdminAsync();
        var second = await (await server.RefreshAsync(first.RefreshToken)).Content.ReadFromJsonAsync<TokenResponse>();

        await server.RefreshAsync(first.RefreshToken); // someone uses the old token: maybe a thief

        // So the newest token of that device stops working too.
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.RefreshAsync(second!.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Reusing_a_token_does_not_log_out_other_devices()
    {
        await using var server = new ApiTestServer();
        var phone = await server.SetupAndLoginAsync(deviceName: "Phone");
        var laptop = await server.LoginAdminOkAsync(deviceName: "Laptop");
        await server.RefreshAsync(phone.RefreshToken);
        await server.RefreshAsync(phone.RefreshToken); // reuse on the phone

        var response = await server.RefreshAsync(laptop.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Expired_refresh_token_is_refused()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        server.Clock.Advance(TimeSpan.FromDays(91)); // Auth:RefreshTokenDays is 90

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.RefreshAsync(tokens.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task A_phone_that_refreshes_regularly_stays_logged_in()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        // 80 days, refresh, 80 more days, refresh: 160 days in total, but never 90 days without use.
        for (var i = 0; i < 2; i++)
        {
            server.Clock.Advance(TimeSpan.FromDays(80));
            var response = await server.RefreshAsync(tokens.RefreshToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            tokens = (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        }
    }

    [Fact]
    public async Task Unknown_refresh_token_is_refused()
    {
        await using var server = new ApiTestServer();
        await server.SetupAndLoginAdminAsync();

        var response = await server.RefreshAsync("made-up-token");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Empty_refresh_token_is_rejected()
    {
        await using var server = new ApiTestServer();

        var response = await server.RefreshAsync("");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Revoked_refresh_token_is_refused()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        // Like "log this phone out" in the settings (that screen comes later).
        await server.WithDatabaseAsync((db, _) =>
            db.RefreshTokens.ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedUtc, DateTime.UtcNow)));

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.RefreshAsync(tokens.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Refresh_is_refused_when_the_account_is_locked()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();
        for (var i = 0; i < 5; i++)
        {
            await server.LoginAsync(password: "wrong password");
        }

        var response = await server.RefreshAsync(tokens.RefreshToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_is_refused_when_the_account_is_deleted()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();
        await server.WithDatabaseAsync(async (_, services) =>
        {
            var users = services.GetRequiredService<UserManager<AppUser>>();
            return await users.DeleteAsync((await users.FindByNameAsync(ApiTestServer.AdminName))!);
        });

        var response = await server.RefreshAsync(tokens.RefreshToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Only_the_hash_of_the_refresh_token_is_saved()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        var saved = await server.WithDatabaseAsync((db, _) => db.RefreshTokens.SingleAsync());

        Assert.NotEqual(tokens.RefreshToken, saved.TokenHash);
        Assert.DoesNotContain(tokens.RefreshToken, saved.TokenHash);
        Assert.Equal(64, saved.TokenHash.Length); // SHA-256 as hex
    }

    [Fact]
    public async Task Two_refreshes_with_the_same_token_at_the_same_time_give_only_one_new_token()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => server.RefreshAsync(tokens.RefreshToken)));

        // At most one request wins. The others see a used token and may even log the device out,
        // but there must never be two working tokens for one device.
        Assert.True(responses.Count(r => r.StatusCode == HttpStatusCode.OK) <= 1);
        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized));
        var workingTokens = await server.WithDatabaseAsync((db, _) => db.RefreshTokens.CountAsync(t => t.RevokedUtc == null));
        Assert.True(workingTokens <= 1, $"Found {workingTokens} working tokens");
    }
}
