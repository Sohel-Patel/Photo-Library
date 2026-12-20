using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Tests.Auth;

public sealed class AccessTokenTests
{
    [Fact]
    public async Task Me_without_a_token_returns_401()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetMeAsync(accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_with_a_garbage_token_returns_401()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetMeAsync("not-a-real-token");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_with_a_valid_token_returns_the_user_and_device()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        var response = await server.GetMeAsync(tokens.AccessToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await response.Content.ReadFromJsonAsync<CurrentUserResponse>();
        var (userId, deviceId) = await server.WithDatabaseAsync(async (db, services) =>
        {
            var user = await services.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(ApiTestServer.AdminName);
            return (user!.Id, db.Devices.Single().Id);
        });
        Assert.Equal(userId, me!.UserId);
        Assert.Equal(ApiTestServer.AdminName, me.UserName);
        Assert.Equal(Roles.Admin, me.Role);
        Assert.Equal(deviceId, me.DeviceId);
    }

    [Fact]
    public async Task Access_token_works_until_it_expires()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        server.Clock.Advance(TimeSpan.FromMinutes(14));

        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(tokens.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task Expired_access_token_is_refused()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        server.Clock.Advance(TimeSpan.FromMinutes(16)); // Auth:AccessTokenMinutes is 15

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.GetMeAsync(tokens.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task Token_made_with_another_key_is_refused()
    {
        await using var server = new ApiTestServer();
        await server.SetupAndLoginAdminAsync();

        // An attacker makes a token that looks right but signs it with their own key.
        var fakeToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "PhotoLibrary",
            Audience = "PhotoLibrary",
            Claims = new Dictionary<string, object>
            {
                ["sub"] = Guid.NewGuid().ToString(),
                ["name"] = "attacker",
                ["role"] = Roles.Admin,
                ["did"] = Guid.NewGuid().ToString(),
            },
            Expires = server.Clock.GetUtcNow().AddMinutes(10).UtcDateTime,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(64)), SecurityAlgorithms.HmacSha256),
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.GetMeAsync(fakeToken)).StatusCode);
    }

    [Fact]
    public async Task Signing_key_file_is_created_in_the_data_folder()
    {
        await using var server = new ApiTestServer();

        Assert.True(File.Exists(Path.Combine(server.StorageRoot, "data", "jwt-signing.key")));
    }

    [Fact]
    public async Task Access_token_still_works_after_a_server_restart()
    {
        var storageRoot = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));
        try
        {
            TokenResponse tokens;
            await using (var first = new ApiTestServer(storageRoot))
            {
                tokens = await first.SetupAndLoginAsync();
            }

            // A new server on the same storage root loads the same signing key.
            await using var second = new ApiTestServer(storageRoot);
            var response = await second.GetMeAsync(tokens.AccessToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(storageRoot))
            {
                Directory.Delete(storageRoot, recursive: true);
            }
        }
    }
}
