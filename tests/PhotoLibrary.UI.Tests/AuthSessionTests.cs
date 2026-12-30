using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Tests;

/// <summary>Login, logout and the automatic refresh of the access token.</summary>
public sealed class AuthSessionTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Login_SavesTheTokens()
    {
        await _app.LoginAsync();

        Assert.Equal("access-1", _app.Store.Tokens?.AccessToken);
        Assert.Equal("refresh-1", _app.Store.Tokens?.RefreshToken);
    }

    [Fact]
    public async Task Login_TellsThePagesThatTheLoginStateChanged()
    {
        var changes = 0;
        _app.Session.LoginStateChanged += () => changes++;

        await _app.LoginAsync();

        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task WrongPassword_GivesTheServerMessage_AndSavesNothing()
    {
        var result = await _app.Session.LoginAsync(FakeServer.UserName, "wrong password", "Test browser", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(FakeServer.WrongPasswordMessage, result.ErrorMessage);
        Assert.Null(_app.Store.Tokens);
    }

    [Fact]
    public async Task Login_Answered429_SaysTooManyTries_NotWrongPassword_AndSavesNothing()
    {
        _app.Server.TooManyLoginTries = true;

        // Even the RIGHT password: the server did not look at it, so the message must not say it is wrong.
        var result = await _app.Session.LoginAsync(FakeServer.UserName, FakeServer.Password, "Test browser", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("Too many tries. Wait a minute and try again.", result.ErrorMessage);
        Assert.DoesNotContain("password", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(_app.Store.Tokens);
    }

    [Fact]
    public async Task Login_AfterTheLimitEnds_WorksAgain()
    {
        _app.Server.TooManyLoginTries = true;
        await _app.Session.LoginAsync(FakeServer.UserName, FakeServer.Password, "Test browser", CancellationToken.None);
        _app.Server.TooManyLoginTries = false;

        var result = await _app.Session.LoginAsync(FakeServer.UserName, FakeServer.Password, "Test browser", CancellationToken.None);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task Login_WhenServerIsDown_SaysTheServerCannotBeReached()
    {
        _app.Server.IsDown = true;

        var result = await _app.Session.LoginAsync(FakeServer.UserName, FakeServer.Password, "Test browser", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(AuthSession.CannotReachServer, result.ErrorMessage);
    }

    [Fact]
    public async Task NotLoggedIn_HasNoAccessToken()
    {
        Assert.Null(await _app.Session.GetAccessTokenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task FreshToken_IsUsedWithoutRefresh()
    {
        await _app.LoginAsync();
        _app.Clock.Advance(TimeSpan.FromMinutes(5));

        var token = await _app.Session.GetAccessTokenAsync(CancellationToken.None);

        Assert.Equal("access-1", token);
        Assert.Equal(0, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task TokenInItsLast20Percent_IsRefreshedFirst()
    {
        await _app.LoginAsync();
        _app.Clock.Advance(TimeSpan.FromMinutes(12.5)); // 2.5 of 15 minutes left

        var token = await _app.Session.GetAccessTokenAsync(CancellationToken.None);

        Assert.Equal("access-2", token);
        Assert.Equal(1, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task ExpiredToken_IsRefreshedFirst()
    {
        await _app.LoginAsync();
        _app.Clock.Advance(TimeSpan.FromMinutes(20)); // the laptop was asleep

        var token = await _app.Session.GetAccessTokenAsync(CancellationToken.None);

        Assert.Equal("access-2", token);
        Assert.Equal(1, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task RefreshTimer_FiresWhen20PercentIsLeft()
    {
        await _app.LoginAsync();

        _app.Clock.Advance(TimeSpan.FromMinutes(12) - TimeSpan.FromSeconds(1));
        await Task.Delay(100);
        Assert.Equal(0, _app.Server.RefreshCalls); // not yet

        _app.Clock.Advance(TimeSpan.FromSeconds(1)); // 3 of 15 minutes left
        await TestApp.WaitUntilAsync(() => _app.Store.Tokens?.AccessToken == "access-2");
        Assert.Equal(1, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task RefreshTimer_WaitsARandomPartOfTheLast20Percent()
    {
        using var session = _app.NewSession(random: () => 1.0); // the largest random value
        await _app.LoginAsync();
        await session.StartAsync(CancellationToken.None);
        _app.Session.Dispose(); // only the new session's timer counts

        _app.Clock.Advance(TimeSpan.FromMinutes(12) + TimeSpan.FromSeconds(44)); // 12 min 44 s: the 45 s are not over
        await Task.Delay(100);
        Assert.Equal(0, _app.Server.RefreshCalls);

        _app.Clock.Advance(TimeSpan.FromSeconds(1)); // 12 min 45 s = 20 % moment + a quarter of the last 20 %
        await TestApp.WaitUntilAsync(() => _app.Store.Tokens?.AccessToken == "access-2");
        Assert.Equal(1, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task TwoTabsWithoutLock_RefreshOnlyOnce()
    {
        await _app.LoginAsync(); // tab 1: its timer waits no extra time
        using var tab2 = _app.NewSession(random: () => 1.0); // tab 2: its timer waits 45 s more
        await tab2.StartAsync(CancellationToken.None);

        _app.Clock.Advance(TimeSpan.FromMinutes(12)); // tab 1 refreshes
        await TestApp.WaitUntilAsync(() => _app.Store.Tokens?.AccessToken == "access-2");
        _app.Clock.Advance(TimeSpan.FromSeconds(45)); // tab 2's timer fires: it finds the new pair in the store
        await Task.Delay(200);

        Assert.Equal(1, _app.Server.RefreshCalls); // the server saw one refresh, not two
        Assert.Equal("access-2", await tab2.GetAccessTokenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RefreshTimer_KeepsRefreshing_AsLongAsTheAppIsOpen()
    {
        await _app.LoginAsync();

        for (var i = 2; i <= 4; i++)
        {
            _app.Clock.Advance(TimeSpan.FromMinutes(12));
            await TestApp.WaitUntilAsync(() => _app.Store.Tokens?.AccessToken == $"access-{i}");
        }

        Assert.Equal(3, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task RefreshRefused_DeletesTokens_AndUserIsLoggedOut()
    {
        await _app.LoginAsync();
        var changes = 0;
        _app.Session.LoginStateChanged += () => changes++;
        _app.Server.RevokeRefreshToken();

        var token = await _app.Session.RefreshAsync("access-1", CancellationToken.None);

        Assert.Null(token);
        Assert.Null(_app.Store.Tokens);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task RefreshWhenServerIsDown_KeepsTheTokens()
    {
        await _app.LoginAsync();
        _app.Server.IsDown = true;

        await Assert.ThrowsAsync<HttpRequestException>(() => _app.Session.RefreshAsync("access-1", CancellationToken.None));

        Assert.Equal("access-1", _app.Store.Tokens?.AccessToken); // still logged in: try again later
    }

    [Fact]
    public async Task TokenThatEndedWhileTheServerWasOff_IsRefreshedWhenItIsBack()
    {
        // The phone is away from home: the server is off for hours. The person must still be logged in when it is back.
        await _app.LoginAsync();
        _app.Server.IsDown = true;
        _app.Clock.Advance(TimeSpan.FromHours(3)); // the access token ended long ago, the refresh timer failed meanwhile

        await Assert.ThrowsAsync<HttpRequestException>(() => _app.Api.GetAsync("api/v1/test"));
        Assert.NotNull(_app.Store.Tokens); // a server that is off never logs anybody out

        _app.Server.IsDown = false;
        var response = await _app.Api.GetAsync("api/v1/test");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("refresh-2", _app.Store.Tokens?.RefreshToken); // a new pair was fetched with the old refresh token
    }

    [Fact]
    public async Task TokensNewerInStore_AreUsed_InsteadOfRefreshingAgain()
    {
        await _app.LoginAsync();
        using var otherTab = _app.NewSession();
        await otherTab.RefreshAsync("access-1", CancellationToken.None); // the other tab got access-2

        var token = await _app.Session.RefreshAsync("access-1", CancellationToken.None);

        Assert.Equal("access-2", token);
        Assert.Equal(1, _app.Server.RefreshCalls); // only the other tab asked the server
    }

    [Fact]
    public async Task TwoCallsAtTheSameTime_RefreshOnlyOnce()
    {
        await _app.LoginAsync();
        _app.Server.RefreshGate = new TaskCompletionSource();
        _app.Clock.Advance(TimeSpan.FromMinutes(13)); // time to refresh (the timer starts one, too)

        var first = _app.Session.GetAccessTokenAsync(CancellationToken.None);
        var second = _app.Session.GetAccessTokenAsync(CancellationToken.None);
        _app.Server.RefreshGate.SetResult(); // the server answers now
        var tokens = await Task.WhenAll(first, second);

        Assert.All(tokens, token => Assert.Equal("access-2", token));
        Assert.Equal(1, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task ARefreshThatHasBegun_IsFinished_AlsoWhenTheCallerIsStopped()
    {
        await _app.LoginAsync();
        _app.Server.RefreshGate = new TaskCompletionSource();
        using var job = new CancellationTokenSource();
        var refresh = _app.Session.RefreshAsync("access-1", job.Token);

        await job.CancelAsync(); // Android stops the job while the server's answer is on its way
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        var finished = _app.Session.WaitForRefreshAsync();
        Assert.False(finished.IsCompleted);
        _app.Server.RefreshGate.SetResult();
        await finished;

        Assert.Equal("refresh-2", _app.Store.Tokens?.RefreshToken); // the server's new one: the old one would log the phone out
        Assert.Equal("access-2", await _app.Session.GetAccessTokenAsync(CancellationToken.None));
        Assert.Equal(1, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task AppNotOnTheScreen_NoRefreshByTheClock_ButTheNextRequestRefreshes()
    {
        await _app.LoginAsync();
        _app.Session.PauseTimer();

        _app.Clock.Advance(TimeSpan.FromMinutes(20));
        await Task.Delay(50);
        Assert.Equal(0, _app.Server.RefreshCalls);

        Assert.Equal("access-2", await _app.Session.GetAccessTokenAsync(CancellationToken.None));
        _app.Clock.Advance(TimeSpan.FromMinutes(20)); // that refresh did not start the clock again
        await Task.Delay(50);
        Assert.Equal(1, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task AppBackOnTheScreen_TheClockRefreshesAgain()
    {
        await _app.LoginAsync();
        _app.Session.PauseTimer();
        _app.Clock.Advance(TimeSpan.FromMinutes(20));

        await _app.Session.ResumeTimerAsync();
        _app.Clock.Advance(TimeSpan.FromSeconds(1));
        for (var i = 0; i < 100 && _app.Server.RefreshCalls == 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(1, _app.Server.RefreshCalls);
    }

    [Fact]
    public async Task Logout_CallsServer_AndDeletesTokens()
    {
        await _app.LoginAsync();

        await _app.Session.LogoutAsync(CancellationToken.None);

        Assert.Equal(1, _app.Server.LogoutCalls);
        Assert.Null(_app.Store.Tokens);
        Assert.Null(await _app.NewSession().RefreshAsync("access-1", CancellationToken.None)); // nothing left to use
    }

    [Fact]
    public async Task Logout_MakesTheOldRefreshTokenUselessOnTheServer()
    {
        await _app.LoginAsync();
        var oldTokens = _app.Store.Tokens!;

        await _app.Session.LogoutAsync(CancellationToken.None);
        _app.Store.Tokens = oldTokens; // as if someone had copied the tokens before the logout

        Assert.Null(await _app.Session.RefreshAsync("access-1", CancellationToken.None));
    }

    [Fact]
    public async Task Logout_WhenServerIsDown_StillDeletesTokens()
    {
        await _app.LoginAsync();
        _app.Server.IsDown = true;

        await _app.Session.LogoutAsync(CancellationToken.None);

        Assert.Null(_app.Store.Tokens);
    }

    [Fact]
    public async Task AppStart_WithTokensFromEarlier_PlansTheRefresh()
    {
        await _app.LoginAsync();
        using var reloadedTab = _app.NewSession(); // the page was reloaded: a new session finds the saved tokens
        await reloadedTab.StartAsync(CancellationToken.None);
        _app.Session.Dispose(); // the old page is gone (its timer too)

        _app.Clock.Advance(TimeSpan.FromMinutes(12));

        await TestApp.WaitUntilAsync(() => _app.Store.Tokens?.AccessToken == "access-2");
    }

    [Fact]
    public async Task RefreshRefused_BecauseTheAccountIsTurnedOff_LogsOut_AndKeepsTheReason()
    {
        await _app.LoginAsync();
        _app.Server.RefreshRefusalReason = "AccountDisabled";

        var token = await _app.Session.RefreshAsync("access-1", CancellationToken.None);

        Assert.Null(token);
        Assert.Null(_app.Store.Tokens);
        Assert.Equal("This account is turned off. Ask the person who runs the server.", _app.Session.LoggedOutNotice);
    }

    [Fact]
    public async Task RefreshRefused_ForAnyOtherReason_HasNoNotice()
    {
        await _app.LoginAsync();
        _app.Server.RevokeRefreshToken();

        await _app.Session.RefreshAsync("access-1", CancellationToken.None);

        Assert.Null(_app.Store.Tokens);
        Assert.Null(_app.Session.LoggedOutNotice);
    }

    [Fact]
    public async Task ANewGoodLogin_ClearsTheTurnedOffNotice()
    {
        await _app.LoginAsync();
        _app.Server.RefreshRefusalReason = "AccountDisabled";
        await _app.Session.RefreshAsync("access-1", CancellationToken.None);
        Assert.NotNull(_app.Session.LoggedOutNotice);
        _app.Server.RefreshRefusalReason = null;

        await _app.LoginAsync();

        Assert.Null(_app.Session.LoggedOutNotice);
    }
}
