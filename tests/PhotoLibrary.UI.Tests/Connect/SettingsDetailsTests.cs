using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// T20, finding 1: the Settings tab took 30 to 40 seconds to open while the server was off, because it waited for the server before it
/// drew anything. <see cref="SettingsDetails"/> starts the questions and returns at once; the page shows "Checking…" meanwhile.
/// </summary>
public sealed class SettingsDetailsTests : IDisposable
{
    private readonly ConnectTestApp _app = new();
    private readonly HoldingHandler _hold = new();

    public void Dispose()
    {
        _hold.Release();
        _app.Dispose();
    }

    // The page's two clients, with every request held back until the test lets go (a server that has not answered yet).
    private async Task<SettingsDetails> LoggedInDetailsAsync()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _hold.InnerHandler = _app.Recorder;
        var page = new HttpClient(
            new AuthorizingHandler(_app.Session) { InnerHandler = ServerHandlers.Create(_app.Connection, _app.Home, _app.Trust, _hold) },
            disposeHandler: false)
        {
            BaseAddress = ServerAddressHandler.PlaceholderBase,
        };
        return new SettingsDetails(new ApiClient(page), new ServerStatusClient(page));
    }

    private int MeCalls => _app.Server.Log.Count(entry => entry.StartsWith("GET /api/v1/auth/me", StringComparison.Ordinal));

    [Fact]
    public async Task Start_ReturnsAtOnce_AndSaysChecking_WhileTheServerHasNotAnswered()
    {
        var details = await LoggedInDetailsAsync();

        details.Start(); // returns although the server has not answered

        Assert.True(details.IsLoading);
        Assert.False(details.Loading.IsCompleted);
        Assert.Equal(new SettingsView(null, UserChecking: true, null, RoomChecking: true), details.View(ServerStatus.On));
    }

    [Fact]
    public async Task WhenTheServerAnswers_TheNameAndTheFreeSpaceAreFilledIn()
    {
        var details = await LoggedInDetailsAsync();
        var changes = 0;
        details.Changed += () => Interlocked.Increment(ref changes);

        details.Start();
        _hold.Release();
        await details.Loading;

        var view = details.View(ServerStatus.On);
        Assert.Equal(FakeServer.UserName, view.UserName);
        Assert.False(view.UserChecking);
        Assert.Equal(StorageView.From(_app.Server.Status), view.Storage);
        Assert.False(view.RoomChecking);
        Assert.True(changes >= 1); // the page was told to draw again
    }

    [Fact]
    public async Task ServerKnownToBeOff_SaysNoChecking_EvenWhileTheQuestionIsStillOnItsWay()
    {
        var details = await LoggedInDetailsAsync();

        details.Start();

        Assert.Equal(new SettingsView(null, UserChecking: false, null, RoomChecking: false), details.View(ServerStatus.Off));
    }

    [Fact]
    public async Task ServerNotKnownYet_SaysCheckingForTheName_AndNothingForTheFreeSpace()
    {
        var details = await LoggedInDetailsAsync();

        details.Start();

        Assert.Equal(new SettingsView(null, UserChecking: true, null, RoomChecking: false), details.View(ServerStatus.Unknown));
    }

    [Fact]
    public async Task ServerThatCannotBeReached_EndsTheLoading_AndShowsNothing()
    {
        var details = await LoggedInDetailsAsync();
        _app.Server.IsDown = true;

        details.Start();
        _hold.Release();
        await details.Loading; // does not throw

        Assert.False(details.IsLoading);
        Assert.Equal(new SettingsView(null, false, null, false), details.View(ServerStatus.Off));
        Assert.False(details.LoginEnded);
    }

    [Fact]
    public async Task SecondStart_WhileTheFirstIsOnItsWay_AsksTheServerOnlyOnce()
    {
        var details = await LoggedInDetailsAsync();

        details.Start();
        details.Start();
        _hold.Release();
        await details.Loading;

        Assert.Equal(1, MeCalls);
    }

    [Fact]
    public async Task StartAgainAfterAnAnswer_AsksAgain_AndKeepsTheOldNameMeanwhile()
    {
        var details = await LoggedInDetailsAsync();
        details.Start();
        _hold.Release();
        await details.Loading;

        details.Start(); // "Check now", or the server came back
        await details.Loading;

        Assert.Equal(2, MeCalls);
        Assert.Equal(FakeServer.UserName, details.View(ServerStatus.On).UserName);
    }

    [Fact]
    public async Task OldNumbers_AreNeverShownAgain_WhileTheNewOnesAreNotThere()
    {
        var details = await LoggedInDetailsAsync();
        details.Start();
        _hold.Release();
        await details.Loading;
        Assert.NotNull(details.View(ServerStatus.On).Storage);

        Assert.Null(details.View(ServerStatus.Off).Storage); // the server went off
        Assert.Null(details.View(ServerStatus.On).Storage);  // and is back, but has not been asked again

        details.Start();
        await details.Loading;
        _app.Server.IsDown = true;
        details.Start(); // "Check now" and nobody answers
        await details.Loading;

        Assert.Null(details.View(ServerStatus.On).Storage);
    }

    [Fact]
    public async Task LoginEndedOnTheServer_IsReported_SoThePageCanGoToLogin()
    {
        var details = await LoggedInDetailsAsync();
        _app.Server.RevokeRefreshToken();
        _app.Clock.Advance(TimeSpan.FromMinutes(16)); // the access token has ended; the refresh is refused

        details.Start();
        _hold.Release();
        await details.Loading;

        Assert.True(details.LoginEnded);
    }
}
