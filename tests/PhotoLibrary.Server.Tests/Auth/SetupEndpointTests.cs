using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.Server.Tests.Auth;

public sealed class SetupEndpointTests
{
    [Fact]
    public async Task First_setup_writes_the_time_the_admin_was_made()
    {
        await using var server = new ApiTestServer();

        await server.SetupAsync();

        var created = await server.WithDatabaseAsync(async (db, _) =>
            (await db.Users.AsNoTracking().SingleAsync()).CreatedAtUtc);
        Assert.Equal(server.Clock.GetUtcNow().UtcDateTime, created);
    }

    [Fact]
    public async Task First_setup_creates_an_admin_account()
    {
        await using var server = new ApiTestServer();

        var response = await server.SetupAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var tokens = await server.LoginAdminOkAsync();
        var me = await (await server.GetMeAsync(tokens.AccessToken)).Content.ReadFromJsonAsync<CurrentUserResponse>();
        Assert.Equal(ApiTestServer.AdminName, me!.UserName);
        Assert.Equal(Roles.Admin, me.Role);
    }

    [Fact]
    public async Task Second_setup_is_refused()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await server.SetupAsync(userName: "intruder", password: "another password");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var userCount = await server.WithDatabaseAsync((db, _) => db.Users.CountAsync());
        Assert.Equal(1, userCount);
    }

    [Fact]
    public async Task Setup_with_a_too_short_password_is_rejected_and_saves_nothing()
    {
        await using var server = new ApiTestServer();

        var response = await server.SetupAsync(password: "short"); // the minimum is 8

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("password", problem!.Errors.Keys);
        var userCount = await server.WithDatabaseAsync((db, _) => db.Users.CountAsync());
        Assert.Equal(0, userCount);
        // Nothing was saved, so setup can still be done.
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync()).StatusCode);
    }

    [Fact]
    public async Task Password_with_only_letters_is_accepted()
    {
        await using var server = new ApiTestServer();

        // No digits, symbols or capital letters needed: only the length counts.
        var response = await server.SetupAsync(password: "onlyletters");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("", "a good password")]
    [InlineData("   ", "a good password")]
    [InlineData("admin", "")]
    public async Task Setup_with_an_empty_user_name_or_password_is_rejected(string userName, string password)
    {
        await using var server = new ApiTestServer();

        var response = await server.SetupAsync(userName, password);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Setup_with_a_bad_character_in_the_user_name_is_rejected()
    {
        await using var server = new ApiTestServer();

        var response = await server.SetupAsync(userName: "bad/name");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("userName", problem!.Errors.Keys);
    }

    [Fact]
    public async Task Two_setups_at_the_same_time_create_only_one_admin()
    {
        await using var server = new ApiTestServer();

        var responses = await Task.WhenAll(Enumerable.Range(1, 5).Select(i => server.SetupAsync(userName: $"admin{i}")));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var userCount = await server.WithDatabaseAsync((db, _) => db.Users.CountAsync());
        Assert.Equal(1, userCount);
    }
}
