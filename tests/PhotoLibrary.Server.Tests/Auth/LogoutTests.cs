using System.Net;
using System.Net.Http.Headers;

namespace PhotoLibrary.Server.Tests.Auth;

/// <summary>POST /api/v1/auth/logout: logs one device out.</summary>
public sealed class LogoutTests
{
    private static Task<HttpResponseMessage> LogoutAsync(ApiTestServer server, string? accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout");
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }
        return server.Client.SendAsync(request);
    }

    [Fact]
    public async Task Logout_Gives204()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        var response = await LogoutAsync(server, tokens.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Logout_ThenRefresh_IsRefused()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        await LogoutAsync(server, tokens.AccessToken);

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.RefreshAsync(tokens.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Logout_OnlyLogsOutThisDevice()
    {
        await using var server = new ApiTestServer();
        var browser = await server.SetupAndLoginAsync(deviceName: "Browser");
        var phone = await server.LoginAdminOkAsync(deviceName: "Phone");

        await LogoutAsync(server, browser.AccessToken);

        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(phone.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Logout_WithoutLogin_Gives401()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await LogoutAsync(server, accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Logout_IsWrittenToTheLog_WithoutTokens()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAdminAsync();

        await LogoutAsync(server, tokens.AccessToken);

        var log = await server.ReadLogAsync();
        Assert.Contains("logged out", log);
        Assert.DoesNotContain(tokens.AccessToken, log);
        Assert.DoesNotContain(tokens.RefreshToken, log);
    }
}
