using System.Net;
using System.Security.Authentication;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Looking at an address: is this a PhotoLibrary server that is ready, and what do we say if not?</summary>
public sealed class ServerConnectorTests : IDisposable
{
    private readonly ConnectTestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task PhotoLibraryServer_IsConnected_AndGivesItsNameAndId()
    {
        var result = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("http://192.168.1.20:5080/", result.Address?.AbsoluteUri);
        Assert.Equal("Home PC", result.Info?.ServerName);
        Assert.Equal(FakeServer.DefaultServerId, result.Info?.ServerId);
    }

    [Fact]
    public async Task HttpsAddressOnTheInternet_IsConnected()
    {
        var result = await _app.Connector.ConnectAsync("https://photos.example.com", CancellationToken.None);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task NoServerAtTheAddress_SaysCannotReach()
    {
        _app.Server.IsDown = true;

        var result = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.Equal(ConnectProblem.CannotReach, result.Problem);
        Assert.StartsWith("Cannot reach 192.168.1.20:5080.", result.Message);
    }

    [Fact]
    public async Task SlowServer_SaysCannotReach_AfterTheTimeLimit()
    {
        _app.Server.InfoAnswer = async cancellationToken =>
        {
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken); // never answers
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        var waiting = _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);
        Assert.False(waiting.IsCompleted);
        _app.Clock.Advance(ServerConnector.Timeout + TimeSpan.FromSeconds(1)); // the pretend clock: no real waiting
        var result = await waiting;

        Assert.Equal(ConnectProblem.CannotReach, result.Problem);
    }

    [Fact]
    public async Task CancelledByThePerson_IsNotReportedAsCannotReach()
    {
        _app.Server.InfoAnswer = async cancellationToken =>
        {
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        using var cancel = new CancellationTokenSource();

        var waiting = _app.Connector.ConnectAsync("192.168.1.20", cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task OtherWebsite_SaysNotAPhotoLibraryServer()
    {
        _app.Server.InfoAnswer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body>Welcome to my router</body></html>"),
        });

        var result = await _app.Connector.ConnectAsync("192.168.1.1", CancellationToken.None);

        Assert.Equal(ConnectProblem.NotPhotoLibrary, result.Problem);
        Assert.Equal("192.168.1.1:5080 answered, but it is not a PhotoLibrary server.", result.Message);
    }

    [Fact]
    public async Task AnswerNotFound_SaysNotAPhotoLibraryServer()
    {
        _app.Server.InfoAnswer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await _app.Connector.ConnectAsync("192.168.1.1", CancellationToken.None);

        Assert.Equal(ConnectProblem.NotPhotoLibrary, result.Problem);
    }

    [Fact]
    public async Task JsonFromAnotherApp_SaysNotAPhotoLibraryServer()
    {
        _app.Server.InfoAnswer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"name":"SomethingElse","version":"2.0","setupDone":true}"""),
        });

        var result = await _app.Connector.ConnectAsync("192.168.1.1", CancellationToken.None);

        Assert.Equal(ConnectProblem.NotPhotoLibrary, result.Problem);
    }

    [Fact]
    public async Task AnswerThatIsFarTooBig_SaysNotAPhotoLibraryServer()
    {
        _app.Server.InfoAnswer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new string('x', 200 * 1024)),
        });

        var result = await _app.Connector.ConnectAsync("192.168.1.1", CancellationToken.None);

        Assert.Equal(ConnectProblem.NotPhotoLibrary, result.Problem);
    }

    [Fact]
    public async Task ServerInSetupMode_SaysFinishTheSetupFirst()
    {
        _app.Server.StartInSetupMode(); // no storage folder yet

        var result = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.Equal(ConnectProblem.NotSetUp, result.Problem);
        Assert.Equal(ConnectTexts.NotSetUp, result.Message);
    }

    [Fact]
    public async Task ServerWithNoAccountYet_SaysFinishTheSetupFirst()
    {
        _app.Server.StartBeforeSetup(); // storage folder chosen, but no admin account

        var result = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.Equal(ConnectProblem.NotSetUp, result.Problem);
    }

    [Fact]
    public async Task ServerWithoutAnId_SaysItIsTooOld()
    {
        _app.Server.ServerId = null;

        var result = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.Equal(ConnectProblem.ServerTooOld, result.Problem);
    }

    [Fact]
    public async Task CertificateProblem_SaysTheCertificateIsNotTrusted()
    {
        _app.Server.InfoAnswer = _ => throw new HttpRequestException("The SSL connection could not be established.", new AuthenticationException("The remote certificate is invalid."));

        var result = await _app.Connector.ConnectAsync("https://photos.example.com", CancellationToken.None);

        Assert.Equal(ConnectProblem.CertificateNotTrusted, result.Problem);
        Assert.Equal(ConnectTexts.CertificateNotTrusted, result.Message);
    }

    [Fact]
    public async Task PlainHttpToTheInternet_IsRefused_AndNothingIsSent()
    {
        var sent = 0;
        _app.Server.InfoAnswer = _ =>
        {
            sent++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        };

        var result = await _app.Connector.ConnectAsync("8.8.8.8", CancellationToken.None);

        Assert.Equal(ConnectProblem.PlainHttpOnInternet, result.Problem);
        Assert.Equal(HomeNetwork.PlainHttpMessage, result.Message);
        Assert.Equal(0, sent);
    }

    [Fact]
    public async Task NameThatIsNotKnown_SaysCannotReach()
    {
        var result = await _app.Connector.ConnectAsync("no-such-pc", CancellationToken.None);

        Assert.Equal(ConnectProblem.CannotReach, result.Problem);
    }

    [Fact]
    public async Task BrokenAddress_IsRefusedBeforeAnythingIsSent()
    {
        var result = await _app.Connector.ConnectAsync("not an address!", CancellationToken.None);

        Assert.Equal(ConnectProblem.NotAnAddress, result.Problem);
        Assert.Equal(ServerAddress.NotAnAddressMessage, result.Message);
    }

    [Fact]
    public async Task Probe_SendsNoToken()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var before = _app.Server.RequestsWithToken;

        await _app.Connector.ProbeAsync(new Uri(ConnectTestApp.HomeAddress), CancellationToken.None);

        Assert.Equal(before, _app.Server.RequestsWithToken); // asking "who are you?" never shows a token
    }
}
