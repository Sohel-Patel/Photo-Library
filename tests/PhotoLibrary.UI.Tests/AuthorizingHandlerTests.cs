using System.Net;

namespace PhotoLibrary.UI.Tests;

/// <summary>The handler in front of the pages' HttpClient: adds the token, and retries once after a 401.</summary>
public sealed class AuthorizingHandlerTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Request_GetsTheAccessToken()
    {
        await _app.LoginAsync();

        var response = await _app.Api.GetAsync("api/v1/test");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task NotLoggedIn_RequestIsSentWithoutToken_AndServerSays401()
    {
        var response = await _app.Api.GetAsync("api/v1/test");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task ServerSays401_TokenIsRefreshed_AndRequestSentAgainOnce()
    {
        await _app.LoginAsync();
        _app.Server.RejectNextTestRequests = 1;

        var response = await _app.Api.PostAsync("api/v1/test", new StringContent("hello"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok:hello", await response.Content.ReadAsStringAsync()); // the body was sent again too
        Assert.Equal(2, _app.Server.TestCalls);
        Assert.Equal(1, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task ServerSays401Twice_GivesUp()
    {
        await _app.LoginAsync();
        _app.Server.RejectNextTestRequests = 5;

        var response = await _app.Api.GetAsync("api/v1/test");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(2, _app.Server.TestCalls); // one try, one retry, no endless loop
    }

    [Fact]
    public async Task ServerSays401_AndRefreshIsRefused_PersonIsLoggedOut()
    {
        await _app.LoginAsync();
        _app.Server.RejectNextTestRequests = 1;
        _app.Server.RevokeRefreshToken();

        var response = await _app.Api.GetAsync("api/v1/test");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(_app.Store.Tokens);
    }
}
