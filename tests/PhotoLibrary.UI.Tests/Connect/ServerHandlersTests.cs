using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>The handlers in front of the app's HttpClients: the chosen server's address, and "plain http only at home".</summary>
public sealed class ServerHandlersTests : IDisposable
{
    private readonly ConnectTestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task RequestsGoToTheChosenServer()
    {
        await _app.SaveServerAsync("http://192.168.1.20:5080/");

        await _app.LoginAsync();

        Assert.Equal("http://192.168.1.20:5080/api/v1/auth/login", _app.Recorder.Requests.Single().AbsoluteUri);
    }

    [Fact]
    public async Task ChangedAddress_IsUsedByTheNextRequest()
    {
        await _app.SaveServerAsync("http://192.168.1.20:5080/");
        await _app.LoginAsync();

        await _app.SaveServerAsync("http://192.168.1.77:5090/"); // the router gave the laptop a new address
        await _app.Session.LogoutAsync(CancellationToken.None);

        Assert.Equal("http://192.168.1.77:5090/api/v1/auth/logout", _app.Recorder.Requests.Last().AbsoluteUri);
    }

    [Fact]
    public async Task QueryOfARequest_IsKept()
    {
        await _app.SaveServerAsync("http://192.168.1.20:5080/");
        using var client = _app.NewClient();

        await client.GetAsync("api/v1/assets?month=2026-12&cursor=abc");

        Assert.Equal("http://192.168.1.20:5080/api/v1/assets?month=2026-12&cursor=abc", _app.Recorder.Requests.Single().AbsoluteUri);
    }

    [Fact]
    public async Task NoServerChosen_TheRequestIsRefused()
    {
        using var client = _app.NewClient();

        var problem = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("api/v1/server/info"));

        Assert.Contains("No server has been chosen", problem.Message);
        Assert.Empty(_app.Recorder.Requests);
    }

    [Fact]
    public async Task RequestToAnotherHost_IsRefused()
    {
        // The access token is added to everything these clients send: they must only talk to the chosen server.
        await _app.SaveServerAsync("http://192.168.1.20:5080/");
        using var client = _app.NewClient();

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://192.168.1.99:5080/api/v1/server/info"));

        Assert.Empty(_app.Recorder.Requests);
    }

    [Fact]
    public async Task HttpToTheInternet_IsStoppedBeforeSending()
    {
        await _app.SaveServerAsync("http://8.8.8.8:5080/");
        using var client = _app.NewClient();

        await Assert.ThrowsAsync<PlainHttpNotAllowedException>(() => client.GetAsync("api/v1/server/info"));

        Assert.Empty(_app.Recorder.Requests); // the pretend server got nothing
    }

    [Fact]
    public async Task LoginToAnInternetHttpAddress_SaysCannotReach_AndSendsNoPassword()
    {
        await _app.SaveServerAsync("http://8.8.8.8:5080/");

        var result = await _app.Session.LoginAsync(FakeServer.UserName, FakeServer.Password, "Galaxy S21 FE", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Empty(_app.Recorder.Requests);
    }

    [Fact]
    public async Task RedirectAnswer_IsNotFollowed_AndIsRefused()
    {
        // "Go to http://some-internet-address" would be a way around the home-network rule.
        await _app.SaveServerAsync();
        var network = new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("http://8.8.8.8/steal") },
        });
        using var client = _app.NewClient(network);

        var problem = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("api/v1/assets"));

        Assert.Contains("does not follow", problem.Message);
        Assert.Equal(1, network.Calls); // only the first request; the redirect was not followed
    }

    [Fact]
    public async Task HttpsToTheInternet_IsSent()
    {
        await _app.SaveServerAsync("https://photos.example.com/");
        using var client = _app.NewClient();

        var response = await client.GetAsync("api/v1/server/info");

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("https://photos.example.com/api/v1/server/info", _app.Recorder.Requests.Single().AbsoluteUri);
    }
}
