using System.Globalization;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Components.Timeline;
using PhotoLibrary.UI.Components.Trash;
using PhotoLibrary.UI.Connect;
using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// T20, finding 1: a tab opens at once, also when the server is off or does not answer. These tests draw the real Photos and Trash grids
/// with Blazor's renderer against a server that never answers, and look at the FIRST draw: it is there before any answer.
/// (The Settings and Backup tabs live in the phone app: their rules are in <see cref="SettingsDetailsTests"/> and the page files are
/// checked in PhotoLibrary.Mobile.Tests.)
/// </summary>
public sealed class TabsDrawAtOnceTests : IDisposable
{
    private readonly ConnectTestApp _app = new();
    private readonly SilentNetwork _silent = new();
    private ServerStatusWatch? _watch;

    public void Dispose()
    {
        _watch?.Dispose();
        _app.Dispose();
    }

    private HttpClient SilentClient() => new(_silent, disposeHandler: false) { BaseAddress = new Uri("http://server/") };

    // The phone app's "is the server on?" watch, after a question that nobody answered: it says "off".
    private async Task<ServerStatusWatch> WatchThatSaysOffAsync()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _watch = new ServerStatusWatch(_app.Connection, _app.Trust, _app.Session, new MemoryLastSeenStore(), _app.Clock, CultureInfo.InvariantCulture);
        _app.Server.IsDown = true;
        await _watch.CheckNowAsync(CancellationToken.None);
        Assert.Equal(ServerStatus.Off, _watch.Status);
        return _watch;
    }

    [Fact]
    public async Task PhotosTab_IsDrawnAtOnce_WhileTheServerDoesNotAnswer()
    {
        var html = await FirstDraw.HtmlAsync<TimelineGrid>(new TimelineClient(SilentClient()), new TrashClient(SilentClient()));

        Assert.Contains("Loading your photos...", html);
        Assert.Contains("data-testid=\"timeline\"", html);
        Assert.Equal(1, _silent.Requests); // the list of months was asked for, and the page did not wait for it
    }

    [Fact]
    public async Task TrashTab_IsDrawnAtOnce_WhileTheServerDoesNotAnswer()
    {
        var html = await FirstDraw.HtmlAsync<TrashGrid>(new TrashClient(SilentClient()));

        Assert.Contains("Loading the trash...", html);
        Assert.Equal(1, _silent.Requests);
    }

    [Fact]
    public async Task PhotosTab_WhenTheServerIsKnownToBeOff_SaysSoAtOnce_InsteadOfLoading()
    {
        var watch = await WatchThatSaysOffAsync();

        var html = await FirstDraw.HtmlAsync<TimelineGrid>(new TimelineClient(SilentClient()), new TrashClient(SilentClient()), watch);

        Assert.Contains("data-testid=\"server-off-box\"", html);
        Assert.DoesNotContain("Loading your photos...", html);
    }

    [Fact]
    public async Task TrashTab_WhenTheServerIsKnownToBeOff_SaysSoAtOnce_InsteadOfLoading()
    {
        var watch = await WatchThatSaysOffAsync();

        var html = await FirstDraw.HtmlAsync<TrashGrid>(new TrashClient(SilentClient()), watch);

        Assert.Contains("data-testid=\"server-off-box\"", html);
        Assert.DoesNotContain("Loading the trash...", html);
    }

    [Fact]
    public async Task RequestThatHitsTheTimeLimit_SaysCannotReach_AndDoesNotThrow()
    {
        // HttpClient's own time limit (100 s in the app; a few ms here). Before T20 this came out as an exception that broke the grid.
        var client = new ServerStatusClient(new HttpClient(_silent) { BaseAddress = new Uri("http://server/"), Timeout = TimeSpan.FromMilliseconds(50) });

        var outcome = await client.GetAsync(CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.True(outcome.CannotReach);
        Assert.Equal(AuthSession.CannotReachServer, outcome.Message);
    }

    [Fact]
    public async Task RequestThatTheCallerCancels_IsStillCancelled_NotCannotReach()
    {
        var client = new ServerStatusClient(SilentClient());
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync(cancel.Token));
    }

    [Fact]
    public async Task TimelineState_TimeLimitReached_ShowsALoadError_InsteadOfThrowing()
    {
        var state = new TimelineState(new TimelineClient(new HttpClient(_silent) { BaseAddress = new Uri("http://server/"), Timeout = TimeSpan.FromMilliseconds(50) }));

        await state.LoadMonthsAsync(CancellationToken.None);

        Assert.Equal(AuthSession.CannotReachServer, state.LoadError);
    }
}
