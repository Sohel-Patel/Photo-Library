using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// Task 4.2b: while the server runs but cannot find its library, <c>server/info</c> answers 503. The phone must see that as
/// "the server is off" (never as "this is another server": no logout, no warning), and the web page must be able to read
/// the reason.
/// </summary>
public sealed class LibraryNotFoundAnswerTests : IDisposable
{
    private static readonly LibraryNotFoundResponse Problem = new(
        "NotFound", "Your photo library was not found", @"The folder E:\Photos is not there. The disk may not be connected.",
        ["Connect the disk."], @"E:\Photos", 30);

    private readonly ConnectTestApp _app = new();
    private readonly MemoryLastSeenStore _store = new();

    public void Dispose() => _app.Dispose();

    private void ServerHasNoLibrary() =>
        _app.Server.InfoAnswer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = JsonContent.Create(Problem),
        });

    // ---- the phone ----

    [Fact]
    public async Task ConnectScreen_503FromTheServer_SaysCannotReach_NotThatItIsAnotherServer()
    {
        ServerHasNoLibrary();

        var result = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.Equal(ConnectProblem.CannotReach, result.Problem);
    }

    // Found on the real phone (check 3.4 step 9): a 503 answer whose body was NOT read made Android finish the body on the main thread
    // when the answer was disposed ("NetworkOnMainThreadException"). The connector must read the body itself, to the end.
    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ConnectScreen_AnswerWeDoNotUse_HasItsBodyReadToTheEnd(HttpStatusCode status)
    {
        var body = new EndWatchingStream("{\"reason\":\"NotFound\"}"u8.ToArray());
        _app.Server.InfoAnswer = _ => Task.FromResult(new HttpResponseMessage(status) { Content = new StreamContent(body) });

        await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.True(body.ReachedEnd);
    }

    private sealed class EndWatchingStream(byte[] bytes) : MemoryStream(bytes)
    {
        public bool ReachedEnd { get; private set; }

        public override int Read(byte[] buffer, int offset, int count) => Watch(base.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Watch(base.Read(buffer));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Watch(await base.ReadAsync(buffer, cancellationToken));

        private int Watch(int read)
        {
            ReachedEnd |= read == 0;
            return read;
        }
    }

    [Fact]
    public async Task TrustQuestion_503FromTheServer_IsCannotReach_AndNoDifferentServerWarning()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var warnings = new List<string>();
        _app.Trust.DifferentServerFound += warnings.Add;
        ServerHasNoLibrary();

        var answer = await _app.Trust.CheckNowAsync(CancellationToken.None);

        Assert.Equal(TrustAnswer.CannotReach, answer);
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task StatusWatch_503FromTheServer_ShowsServerIsOff_WithTheLastSeenTime()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        using var watch = new ServerStatusWatch(_app.Connection, _app.Trust, _app.Session, _store, _app.Clock, System.Globalization.CultureInfo.InvariantCulture);
        await watch.Resume();
        Assert.Equal(ServerStatus.On, watch.Status);

        ServerHasNoLibrary();
        await watch.CheckNowAsync(CancellationToken.None);

        Assert.Equal(ServerStatus.Off, watch.Status);
        Assert.Equal("Server is off · last seen 10:00", watch.Text);
    }

    [Fact]
    public async Task TheSavedLogin_IsKept_WhileTheServerHasNoLibrary()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        ServerHasNoLibrary();

        await _app.Trust.CheckNowAsync(CancellationToken.None);

        Assert.NotNull(_app.ServerStore.Saved);
        Assert.NotNull(_app.TokenStore.Tokens);
    }

    // ---- the web page ----

    [Fact]
    public async Task ApiClient_503WithTheReason_ThrowsLibraryNotFound_WithTheWords()
    {
        var api = NewApiClient(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = JsonContent.Create(Problem) });

        var error = await Assert.ThrowsAsync<LibraryNotFoundException>(() => api.GetServerInfoAsync(CancellationToken.None));

        Assert.Equal(Problem.Headline, error.Details!.Headline);
        Assert.Equal(Problem.Steps, error.Details.Steps);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
    }

    [Fact]
    public async Task LibraryNotFound_IsAnHttpRequestException_SoOldCallersStillSeeAnUnreachableServer()
    {
        var api = NewApiClient(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = JsonContent.Create(Problem) });

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => api.GetServerInfoAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ApiClient_503WithoutAReason_HasNoDetails_SoThePageSaysCannotReachTheServer()
    {
        var api = NewApiClient(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("<html>Bad gateway</html>") });

        var error = await Assert.ThrowsAsync<LibraryNotFoundException>(() => api.GetServerInfoAsync(CancellationToken.None));

        Assert.Null(error.Details);
    }

    [Fact]
    public async Task ApiClient_OtherErrors_StayPlainHttpRequestExceptions()
    {
        var api = NewApiClient(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => api.GetServerInfoAsync(CancellationToken.None));

        Assert.IsNotType<LibraryNotFoundException>(error);
    }

    [Fact]
    public async Task ApiClient_NormalAnswer_StillWorks()
    {
        var info = new ServerInfoResponse("PhotoLibrary", "1.0.0", SetupDone: true, StorageReady: true, "Home", Guid.NewGuid());
        var api = NewApiClient(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(info) });

        var answer = await api.GetServerInfoAsync(CancellationToken.None);

        Assert.Equal("Home", answer.ServerName);
    }

    private static ApiClient NewApiClient(HttpResponseMessage answer) =>
        new(new HttpClient(new StubHandler(_ => answer)) { BaseAddress = new Uri("http://localhost:5080/") });
}
