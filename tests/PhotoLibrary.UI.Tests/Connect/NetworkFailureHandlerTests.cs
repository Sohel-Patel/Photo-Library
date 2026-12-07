using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// On the phone, a cut connection comes out of Android's network handler as a Java IOException ("unexpected end of stream"),
/// not as an HttpRequestException. This was found on the real phone: the app showed "An unhandled error has occurred"
/// instead of "cannot reach the server". Here an IOException stands in for it.
/// </summary>
public sealed class NetworkFailureHandlerTests : IDisposable
{
    private readonly ConnectTestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task CutConnection_BecomesAnHttpRequestException_WithTheCauseKept()
    {
        var cause = new IOException("unexpected end of stream");
        using var client = new HttpClient(Failing(cause));

        var thrown = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://192.168.1.20:5080/"));

        Assert.Same(cause, thrown.InnerException);
    }

    [Fact]
    public async Task AnHttpRequestException_PassesThroughUnchanged()
    {
        var original = new HttpRequestException("no route to host");
        using var client = new HttpClient(Failing(original));

        var thrown = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://192.168.1.20:5080/"));

        Assert.Same(original, thrown);
    }

    [Fact]
    public async Task CallerGivingUp_IsNotMadeIntoANetworkError()
    {
        using var client = new HttpClient(Failing(new OperationCanceledException()));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("http://192.168.1.20:5080/"));
    }

    [Fact]
    public async Task ConnectScreen_SaysCannotReach_WhenTheConnectionIsCut()
    {
        var connector = new ServerConnector(Failing(new IOException("unexpected end of stream")), _app.Home, _app.Clock);

        var result = await connector.ConnectAsync(ConnectTestApp.HomeAddress, CancellationToken.None);

        Assert.Equal(ConnectProblem.CannotReach, result.Problem);
    }

    [Fact]
    public async Task Start_StaysLoggedInAndSaysOffline_WhenTheConnectionIsCut()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync(); // while the server was on
        var connector = new ServerConnector(Failing(new IOException("unexpected end of stream")), _app.Home, _app.Clock);
        var start = new AppStart(_app.Connection, new ServerTrust(_app.Connection, connector), _app.Session);

        var decision = await start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Home, decision.Page);
        Assert.False(decision.ServerReachable);
    }

    /// <summary>A real-looking last handler that always fails with this exception, wrapped like the phone app does.</summary>
    private static NetworkFailureHandler Failing(Exception failure) =>
        new() { InnerHandler = new ThrowingHandler(failure) };

    private sealed class ThrowingHandler(Exception failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw failure;
    }
}
