using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.UI.Connect;
using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Keeps "last seen" in memory, like the phone's Preferences do, and counts how often it was written.</summary>
internal sealed class MemoryLastSeenStore : ILastSeenStore
{
    public DateTimeOffset? Saved { get; set; }

    public int SaveCount { get; private set; }

    public int DeleteCount { get; private set; }

    public DateTimeOffset? Read() => Saved;

    public void Save(DateTimeOffset lastSeen)
    {
        Saved = lastSeen;
        SaveCount++;
    }

    public void Delete()
    {
        Saved = null;
        DeleteCount++;
    }
}

/// <summary>
/// "Is the home server on?" The watch asks every 30 seconds while the app is on the screen, hears every answer of
/// <see cref="ServerTrust"/>, and says "Server is on" or "Server is off · last seen 10:00". All on the fake clock: no test waits.
/// </summary>
public sealed class ServerStatusWatchTests : IDisposable
{
    private readonly ConnectTestApp _app = new();
    private readonly MemoryLastSeenStore _store = new();
    private readonly CancellationToken _ct = CancellationToken.None;
    private ServerStatusWatch? _watch;

    // The pretend clock says 10:00 (UTC, which is the "phone's" time zone in the tests).
    public void Dispose()
    {
        _watch?.Dispose();
        _app.Dispose();
    }

    private ServerStatusWatch Watch => _watch ?? throw new InvalidOperationException("Call StartAsync first.");

    // A saved server, a login, and a watch that has not heard anything yet.
    private async Task StartAsync()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _watch = NewWatch();
        _app.Server.Log.Clear();
    }

    private ServerStatusWatch NewWatch() =>
        new(_app.Connection, _app.Trust, _app.Session, _store, _app.Clock, CultureInfo.InvariantCulture);

    // The fake clock moves; the timer's check runs in the background. Waits until it has finished (not only started).
    private async Task AdvanceAsync(TimeSpan time)
    {
        _app.Clock.Advance(time);
        await TestApp.WaitUntilAsync(() => !Watch.IsChecking);
    }

    // ----- The regular check -----

    [Fact]
    public async Task Watch_ChecksEvery30Seconds_OnlyWhileResumed()
    {
        await StartAsync();

        _app.Clock.Advance(TimeSpan.FromMinutes(5)); // the app has not been shown yet
        Assert.Equal(0, _app.Server.InfoCalls);

        await Watch.Resume();
        Assert.Equal(1, _app.Server.InfoCalls);
        await AdvanceAsync(TimeSpan.FromSeconds(29));
        Assert.Equal(1, _app.Server.InfoCalls); // not yet
        await AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, _app.Server.InfoCalls);
        await AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(3, _app.Server.InfoCalls);

        Watch.Pause(); // the app goes to the background: no questions, the battery is spared
        _app.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(3, _app.Server.InfoCalls);
    }

    [Fact]
    public async Task Watch_Resume_ChecksAtOnce()
    {
        await StartAsync();
        await Watch.Resume();
        Watch.Pause();
        _app.Server.Log.Clear();
        _app.Clock.Advance(TimeSpan.FromMinutes(2)); // away from the screen for a while

        await Watch.Resume(); // back: asks now, not after 30 more seconds

        Assert.Equal(1, _app.Server.InfoCalls);
        Assert.Equal(ServerStatus.On, Watch.Status);
    }

    [Fact]
    public async Task Resume_WhenAlreadyChecking_DoesNotAskTwice()
    {
        await StartAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.Server.InfoAnswer = async cancellationToken =>
        {
            await gate.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ServerInfoResponse(ProductInfo.Name, "1.0.0", true, true, "Home PC", FakeServer.DefaultServerId)),
            };
        };

        var first = Watch.Resume();
        var second = Watch.CheckNowAsync(_ct); // a tap on "Check now" while the first question is still on its way
        await TestApp.WaitUntilAsync(() => _app.Server.InfoCalls == 1);
        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, _app.Server.InfoCalls);
    }

    [Fact]
    public async Task Watch_DoesNothing_WhenNobodyIsLoggedIn()
    {
        await _app.SaveServerAsync(); // a server, but no login
        _watch = NewWatch();
        _app.Server.Log.Clear();

        await Watch.Resume();
        _app.Clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(0, _app.Server.InfoCalls);
        Assert.Equal(ServerStatus.Unknown, Watch.Status);
    }

    [Fact]
    public async Task Watch_DoesNothing_WhenNoServerIsChosen()
    {
        _watch = NewWatch();

        await Watch.Resume();

        Assert.Empty(_app.Server.Log);
        Assert.Equal(ServerStatus.Unknown, Watch.Status);
    }

    // ----- The server goes off, and comes back -----

    [Fact]
    public async Task ServerStops_StatusOffWithin30Seconds()
    {
        await StartAsync();
        await Watch.Resume();
        Assert.True(Watch.IsOnline);
        Assert.Equal("Server is on", Watch.Text);
        var changes = 0;
        Watch.Changed += () => changes++;

        _app.Server.IsDown = true; // the laptop is switched off
        await AdvanceAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ServerStatus.Off, Watch.Status);
        Assert.False(Watch.IsOnline);
        Assert.Equal("Server is off · last seen 10:00", Watch.Text);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task ServerSilent_OffAfterTheTimeLimit()
    {
        await StartAsync();
        _app.Server.InfoAnswer = async cancellationToken =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); // the laptop is gone: nobody answers
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        var resumed = Watch.Resume();
        _app.Clock.Advance(TimeSpan.FromSeconds(2.9));
        Assert.False(resumed.IsCompleted);
        Assert.Equal(ServerStatus.Unknown, Watch.Status); // still waiting
        _app.Clock.Advance(TimeSpan.FromSeconds(0.2)); // 3 seconds are over
        await resumed;

        Assert.Equal(ServerStatus.Off, Watch.Status);
        Assert.Equal("Server is off", Watch.Text); // never seen on
    }

    [Fact]
    public async Task FailedRequest_TurnsOffWithoutWaitingForTheTimer()
    {
        await StartAsync();
        await Watch.Resume();
        var page = _app.NewPageClient();

        _app.Server.IsDown = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => page.GetAsync("api/v1/test")); // a month that cannot load, say

        await TestApp.WaitUntilAsync(() => Watch.Status == ServerStatus.Off); // the fake clock did not move
    }

    [Fact]
    public async Task FailedRequest_WhileTheAppIsInTheBackground_AsksNothing()
    {
        await StartAsync();
        var page = _app.NewPageClient();
        _app.Server.IsDown = true;
        _app.Server.Log.Clear();

        await Assert.ThrowsAsync<HttpRequestException>(() => page.GetAsync("api/v1/test"));
        await Task.Delay(50); // time for a check, if the code were to start one

        Assert.False(Watch.IsChecking);
        Assert.Equal(ServerStatus.Unknown, Watch.Status);
    }

    [Fact]
    public async Task AfterOff_ServerOnAgain_SaysOnAndRaisesCameBackOnline()
    {
        await StartAsync();
        await Watch.Resume();
        var cameBack = 0;
        Watch.CameBackOnline += () => cameBack++;
        _app.Server.IsDown = true;
        await AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, cameBack);

        _app.Server.IsDown = false;
        await AdvanceAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ServerStatus.On, Watch.Status);
        Assert.Equal(1, cameBack);
    }

    [Fact]
    public async Task TheFirstAnswerOn_IsNotAComeback()
    {
        await StartAsync();
        var cameBack = 0;
        Watch.CameBackOnline += () => cameBack++;

        await Watch.Resume();
        await AdvanceAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, cameBack);
    }

    [Fact]
    public async Task AppStartedAwayFromHome_ThenServerComesBack_RaisesCameBackOnline()
    {
        await StartAsync();
        _app.Server.IsDown = true;
        await Watch.Resume();
        Assert.Equal(ServerStatus.Off, Watch.Status);
        var cameBack = 0;
        Watch.CameBackOnline += () => cameBack++;

        _app.Server.IsDown = false;
        await AdvanceAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, cameBack);
    }

    [Fact]
    public async Task CameBackOnline_RetriesFailedMonthsAndMonthList()
    {
        await StartAsync();
        var library = _app.Server.Timeline;
        library.Months.Add(new("2026-12", 5));
        var page = _app.NewPageClient();

        // A grid whose month list could not load, a grid whose month failed, and a trash page that could not load.
        var brokenList = new TimelineState(new TimelineClient(page));
        var brokenMonth = new TimelineState(new TimelineClient(page));
        await brokenMonth.LoadMonthsAsync(_ct);
        brokenMonth.SetNear("2026-12", true);
        library.MonthsThatFail.Add("2026-12");
        await brokenMonth.LoadPendingAsync(_ct);
        var trash = new TrashState(new TrashClient(page));
        _app.Server.IsDown = true;
        await brokenList.LoadMonthsAsync(_ct);
        await trash.LoadAsync(_ct);
        Assert.NotNull(brokenList.LoadError);
        Assert.NotNull(brokenMonth.Months[0].Error);
        Assert.NotNull(trash.LoadError);

        // Like the grids do: when the server is back, they retry what failed.
        Watch.CameBackOnline += () =>
        {
            _ = brokenList.RetryFailedAsync(_ct);
            _ = brokenMonth.RetryFailedAsync(_ct);
            _ = trash.RetryFailedAsync(_ct);
        };
        await Watch.Resume();
        Assert.Equal(ServerStatus.Off, Watch.Status);
        _app.Server.IsDown = false;
        library.MonthsThatFail.Clear();
        await AdvanceAsync(TimeSpan.FromSeconds(30)); // no tap on "Try again" anywhere

        await TestApp.WaitUntilAsync(() => brokenList.MonthsLoaded && trash.IsLoaded && brokenMonth.Months[0].IsLoaded);
        Assert.Null(brokenList.LoadError);
        Assert.Null(brokenMonth.Months[0].Error);
        Assert.Null(trash.LoadError);
    }

    // ----- Another server at the address -----

    [Fact]
    public async Task DifferentServer_DoesNotSayOff()
    {
        await StartAsync();
        await Watch.Resume();
        var changes = 0;
        var cameBack = 0;
        var messages = new List<string>();
        Watch.Changed += () => changes++;
        Watch.CameBackOnline += () => cameBack++;
        _app.Trust.DifferentServerFound += messages.Add;

        _app.Server.ServerId = ConnectTestApp.OtherServerId; // a café's Wi-Fi hands out the same address
        await AdvanceAsync(TimeSpan.FromSeconds(30));

        Assert.Single(messages); // the Connect screen's message is the app's way to say it
        Assert.Equal(ServerStatus.On, Watch.Status); // not "off", not a new "on"
        Assert.Equal(0, changes);
        Assert.Equal(0, cameBack);
    }

    [Fact]
    public async Task DifferentServer_BeforeTheFirstAnswer_StaysUnknown()
    {
        await StartAsync();
        _app.Server.ServerId = ConnectTestApp.OtherServerId;

        await Watch.Resume();

        Assert.Equal(ServerStatus.Unknown, Watch.Status);
    }

    // ----- "Last seen" -----

    [Fact]
    public async Task LastSeen_IsSavedAndReadAfterRestart()
    {
        await StartAsync();
        await Watch.Resume(); // 10:00:00, on
        await AdvanceAsync(TimeSpan.FromSeconds(30)); // 10:00:30, still on
        _app.Server.IsDown = true;
        await AdvanceAsync(TimeSpan.FromSeconds(30)); // 10:01:00: off; the last time it was seen on was 10:00:30

        Assert.Equal(new DateTimeOffset(2026, 12, 7, 10, 0, 30, TimeSpan.Zero), _store.Saved);

        // The app is closed and opened again, away from home.
        Watch.Dispose();
        var restarted = NewWatch();
        _watch = restarted;
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 10, 0, 30, TimeSpan.Zero), restarted.LastSeen);
        Assert.Equal(ServerStatus.Unknown, restarted.Status);
        await restarted.Resume();
        Assert.Equal("Server is off · last seen 10:00", restarted.Text);
    }

    [Fact]
    public async Task LastSeenText_IsNullBeforeTheServerWasSeen_AndTheTimeAfterwards()
    {
        await StartAsync();
        Assert.Null(Watch.LastSeenText);

        await Watch.Resume(); // 10:00, on

        Assert.Equal("10:00", Watch.LastSeenText);
    }

    [Fact]
    public async Task NetworkChanged_ChecksAtOnce_OnlyWhileOnTheScreen()
    {
        await StartAsync();

        await Watch.NetworkChanged(); // the app was never shown: it asks nothing
        Assert.Equal(0, _app.Server.InfoCalls);

        await Watch.Resume();
        Assert.Equal(1, _app.Server.InfoCalls);
        _app.Server.IsDown = true; // the phone left the home Wi-Fi
        await Watch.NetworkChanged(); // on the screen: asks now, not after 30 more seconds
        Assert.Equal(ServerStatus.Off, Watch.Status);

        _app.Server.IsDown = false; // back on the home Wi-Fi, but the app is in the background
        Watch.Pause();
        await Watch.NetworkChanged(); // the battery is spared: nothing is asked
        Assert.Equal(1, _app.Server.InfoCalls);
        Assert.Equal(ServerStatus.Off, Watch.Status);
    }

    [Fact]
    public async Task LastSeen_IsWrittenAtMostOncePerMinute_WhileTheServerIsOn()
    {
        await StartAsync();

        await Watch.Resume(); // 10:00:00
        await AdvanceAsync(TimeSpan.FromSeconds(30)); // 10:00:30
        Assert.Equal(1, _store.SaveCount);
        await AdvanceAsync(TimeSpan.FromSeconds(30)); // 10:01:00
        Assert.Equal(2, _store.SaveCount);
        await AdvanceAsync(TimeSpan.FromSeconds(30)); // 10:01:30
        Assert.Equal(2, _store.SaveCount);
    }

    [Fact]
    public async Task LastSeen_Yesterday_ShowsInTheChip()
    {
        _store.Saved = new DateTimeOffset(2026, 12, 6, 18, 42, 0, TimeSpan.Zero); // the app was closed away from home yesterday
        await StartAsync();
        _app.Server.IsDown = true;

        await Watch.Resume();

        Assert.Equal("Server is off · last seen yesterday 18:42", Watch.Text);
    }

    [Fact]
    public async Task LoggingOut_ForgetsLastSeen()
    {
        await StartAsync();
        await Watch.Resume();
        Assert.NotNull(_store.Saved);

        await _app.Session.LogoutAsync(_ct);

        await TestApp.WaitUntilAsync(() => _store.Saved is null);
        Assert.Equal(ServerStatus.Unknown, Watch.Status);
        Assert.Null(Watch.LastSeen);
    }

    [Fact]
    public async Task ChoosingAnotherServer_ForgetsLastSeen()
    {
        await StartAsync();
        await Watch.Resume();
        Assert.NotNull(_store.Saved);

        await _app.Connection.SaveAsync(new SavedServer(new Uri("http://192.168.1.99:5080/"), ConnectTestApp.OtherServerId, "Other PC"), _ct);

        Assert.Null(_store.Saved);
        Assert.Null(Watch.LastSeen);
        Assert.Equal(ServerStatus.Unknown, Watch.Status);
    }

    [Fact]
    public async Task SameServerAtANewAddress_KeepsLastSeen()
    {
        await StartAsync();
        await Watch.Resume();

        await _app.SaveServerAsync("http://192.168.1.77:5080/"); // the same server (same id), a new address

        Assert.NotNull(_store.Saved);
        Assert.Equal(ServerStatus.On, Watch.Status);
    }

    [Fact]
    public async Task ForgettingTheServer_ForgetsLastSeen()
    {
        await StartAsync();
        await Watch.Resume();

        await _app.Connection.ForgetAsync(_ct);

        Assert.Null(_store.Saved);
        Assert.Equal(ServerStatus.Unknown, Watch.Status);
    }
}
