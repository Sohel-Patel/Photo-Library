using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// "Is it still MY server?" A café Wi-Fi can give out the same IP address as the home network. Before anything private
/// (password, access token, refresh token) is sent, the app asks <c>server/info</c> and compares the server's id. These tests
/// read the pretend server's log: it lists every request that reached it, in order.
/// </summary>
public sealed class ServerTrustTests : IDisposable
{
    private const string Info = "GET /api/v1/server/info";
    private const string TestWithToken = "GET /api/v1/test +token";

    private readonly ConnectTestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task ServerIsAskedWhoItIs_BeforeThePasswordIsSent()
    {
        await _app.SaveServerAsync();

        await _app.LoginAsync();

        Assert.Equal([Info, "POST /api/v1/auth/login"], _app.Server.Log);
    }

    [Fact]
    public async Task WhileNothingChanged_TheServerIsNotAskedAgain()
    {
        var page = await LoggedInPageAsync();
        _app.Server.Log.Clear();

        await page.GetAsync("api/v1/test");
        await page.GetAsync("api/v1/test");
        await page.GetAsync("api/v1/test");

        Assert.Equal([TestWithToken, TestWithToken, TestWithToken], _app.Server.Log); // no question in between
    }

    [Fact]
    public async Task AfterTheNetworkChanged_TheServerIsAskedAgain_BeforeTheNextToken()
    {
        var page = await LoggedInPageAsync();
        _app.Server.Log.Clear();

        _app.Trust.Reset(); // the phone says: the network changed (or the app came back to the screen)
        await page.GetAsync("api/v1/test");

        Assert.Equal([Info, TestWithToken], _app.Server.Log);
    }

    [Fact]
    public async Task AfterTheServerWasUnreachable_TheServerIsAskedAgain_BeforeTheNextToken()
    {
        var page = await LoggedInPageAsync();
        _app.Server.IsDown = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => page.GetAsync("api/v1/test"));
        _app.Server.IsDown = false;
        _app.Server.Log.Clear();

        await page.GetAsync("api/v1/test");

        Assert.Equal([Info, TestWithToken], _app.Server.Log);
    }

    [Fact]
    public async Task ChoosingAnotherAddress_AsksTheServerAtTheNewAddress()
    {
        var page = await LoggedInPageAsync();
        await _app.SaveServerAsync("http://192.168.1.77:5080/"); // the same server, a new address
        _app.Server.Log.Clear();

        await page.GetAsync("api/v1/test");

        Assert.Equal([Info, TestWithToken], _app.Server.Log);
    }

    [Fact]
    public async Task TheYesFromTheStart_IsKept_SoTheFirstRequestDoesNotAskAgain()
    {
        var page = await LoggedInPageAsync();
        _app.Server.Log.Clear();
        _app.Trust.Reset();

        var decision = await _app.Start.DecideAsync(CancellationToken.None); // asks once at the start
        await page.GetAsync("api/v1/test");

        Assert.Equal(StartPage.Home, decision.Page);
        Assert.Equal([Info, TestWithToken], _app.Server.Log);
    }

    // ----- Another server at the address: nothing is sent -----

    [Fact]
    public async Task DifferentServerAtTheAddress_GetsNoAccessToken()
    {
        var page = await LoggedInPageAsync();
        _app.Trust.Reset();
        _app.Server.ServerId = ConnectTestApp.OtherServerId; // the stranger's server
        _app.Server.Log.Clear();

        await Assert.ThrowsAsync<DifferentServerException>(() => page.GetAsync("api/v1/test"));

        Assert.Equal([Info], _app.Server.Log); // the question, and nothing else
    }

    [Fact]
    public async Task DifferentServerAtTheAddress_GetsNoRefreshToken()
    {
        var page = await LoggedInPageAsync();
        _app.Trust.Reset();
        _app.Server.ServerId = ConnectTestApp.OtherServerId;
        _app.Server.Log.Clear();
        _app.Clock.Advance(TimeSpan.FromMinutes(20)); // the access token ended: the app wants to refresh

        await Assert.ThrowsAsync<DifferentServerException>(() => page.GetAsync("api/v1/test"));

        Assert.Equal(0, _app.Server.RefreshCalls);
        Assert.DoesNotContain(_app.Server.Log, entry => entry.Contains("refresh") || entry.Contains("+token"));
        Assert.NotNull(_app.TokenStore.Tokens); // the login is kept: it is still good for the real server
    }

    [Fact]
    public async Task DifferentServerAtTheAddress_GetsNoPassword_AndTheMessageSaysWhy()
    {
        await _app.SaveServerAsync();
        _app.Server.ServerId = ConnectTestApp.OtherServerId;

        var result = await _app.Session.LoginAsync(FakeServer.UserName, FakeServer.Password, "Galaxy S21 FE", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("not the one you logged in to", result.ErrorMessage);
        Assert.Equal([Info], _app.Server.Log);
    }

    [Fact]
    public async Task AddressThatIsNotAPhotoLibraryServerAnyMore_GetsNothingEither()
    {
        var page = await LoggedInPageAsync();
        _app.Trust.Reset();
        _app.Server.InfoAnswer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>café login page</html>") });
        _app.Server.Log.Clear();

        await Assert.ThrowsAsync<DifferentServerException>(() => page.GetAsync("api/v1/test"));

        Assert.Equal([Info], _app.Server.Log);
    }

    [Fact]
    public async Task DifferentServer_IsAnnounced_SoTheAppCanShowTheMessage()
    {
        var page = await LoggedInPageAsync();
        _app.Trust.Reset();
        _app.Server.ServerId = ConnectTestApp.OtherServerId;
        var messages = new List<string>();
        _app.Trust.DifferentServerFound += messages.Add;

        await Assert.ThrowsAsync<DifferentServerException>(() => page.GetAsync("api/v1/test"));

        Assert.Single(messages);
        Assert.Contains("not the one you logged in to", messages[0]);
    }

    [Fact]
    public async Task UnreachableServer_GetsNothing_AndTheMessageSaysCannotReach()
    {
        var page = await LoggedInPageAsync();
        _app.Trust.Reset();
        _app.Server.IsDown = true;

        var problem = await Assert.ThrowsAsync<HttpRequestException>(() => page.GetAsync("api/v1/test"));

        Assert.StartsWith("Cannot reach", problem.Message); // not the "different server" message
        Assert.Empty(_app.Server.Log.Skip(2)); // only the login's two lines; nothing new reached the server
    }

    // ----- Many requests, and a network that changes while asking -----

    [Fact]
    public async Task ManyRequestsAtTheSameMoment_ShareOneQuestion()
    {
        var page = await LoggedInPageAsync();
        _app.Trust.Reset();
        var gate = HoldTheAnswer();
        _app.Server.Log.Clear();

        var requests = Enumerable.Range(0, 5).Select(_ => page.GetAsync("api/v1/test")).ToList();
        await TestApp.WaitUntilAsync(() => _app.Server.InfoCalls == 1);
        await Task.Delay(100); // time for a second question, if the code were to ask one
        Assert.Equal(1, _app.Server.InfoCalls);
        gate.SetResult();
        var answers = await Task.WhenAll(requests);

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        Assert.Equal(1, _app.Server.InfoCalls);
    }

    [Fact]
    public async Task NetworkChangedWhileAsking_TheOldAnswerIsNotTrusted_AndTheServerIsAskedAgain()
    {
        var page = await LoggedInPageAsync();
        _app.Trust.Reset();
        var gate = HoldTheAnswer();
        _app.Server.Log.Clear();

        var request = page.GetAsync("api/v1/test");
        await TestApp.WaitUntilAsync(() => _app.Server.InfoCalls == 1);
        _app.Trust.Reset(); // the café's Wi-Fi took over while the first answer was on its way
        gate.SetResult();
        var answer = await request;

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(2, _app.Server.InfoCalls); // the first answer was thrown away
    }

    // ----- Helpers -----

    private async Task<HttpClient> LoggedInPageAsync()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        return _app.NewPageClient();
    }

    /// <summary>The next "who are you?" waits until the test completes the returned source, then answers with the right server.</summary>
    private TaskCompletionSource HoldTheAnswer()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = true;
        _app.Server.InfoAnswer = async cancellationToken =>
        {
            if (first)
            {
                first = false;
                await gate.Task.WaitAsync(cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ServerInfoResponse(ProductInfo.Name, "1.0.0", true, true, "Home PC", FakeServer.DefaultServerId)),
            };
        };
        return gate;
    }
}
