using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;
using PhotoLibrary.UI.Account;
using PhotoLibrary.UI.Tests.Connect;

namespace PhotoLibrary.UI.Tests;

/// <summary>The phone's login rules of task 4.6g: the admin is not for the phone, a turned-off account says so, "Change password" keeps the phone logged in.</summary>
public sealed class PhoneLoginRulesTests : IDisposable
{
    private readonly ConnectTestApp _app = new();

    public void Dispose() => _app.Dispose();

    private Task<LoginResult> LoginAsync(string password = FakeServer.Password) =>
        _app.Session.LoginAsync(FakeServer.UserName, password, "Pixel 8", CancellationToken.None);

    [Fact]
    public async Task ThePhoneTellsTheServerItIsAPhone()
    {
        await _app.SaveServerAsync();

        await LoginAsync();

        Assert.Equal([LoginClients.Phone], _app.Server.LoginClients);
    }

    [Fact]
    public async Task AdminLogin_OnPhone_SavesNothing_AndShowsTheMessage()
    {
        await _app.SaveServerAsync();
        _app.Server.LoginUserIsAdmin = true;

        var result = await LoginAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(AuthSession.AdminNotOnPhoneText, result.ErrorMessage);
        Assert.StartsWith("This is the admin account. It is only for running the server on a computer.", result.ErrorMessage, StringComparison.Ordinal);
        Assert.False(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Null(await _app.TokenStore.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AdminWrongPassword_StaysThePlainWrongPassword()
    {
        await _app.SaveServerAsync();
        _app.Server.LoginUserIsAdmin = true;

        var result = await LoginAsync("wrong");

        Assert.Equal(FakeServer.WrongPasswordMessage, result.ErrorMessage); // nobody learns which names are admins
    }

    [Fact]
    public async Task AnAdminToken_FromAServerThatForgotTheRule_IsNeverSaved()
    {
        await _app.SaveServerAsync();
        _app.Server.IssueAdminJwt = true; // the server lets the admin in on the phone: the app's own check says no

        var result = await LoginAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(AuthSession.AdminNotOnPhoneText, result.ErrorMessage);
        Assert.Null(await _app.TokenStore.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task TheWebApp_DoesNotRefuseAnAdminToken()
    {
        // The same session type in the web app (client "web"): the admin logs in there.
        using var web = new AuthSession(_app.NewClient(), _app.TokenStore, new NoCrossTabLock(), _app.Clock, () => 0);
        await _app.SaveServerAsync();
        _app.Server.IssueAdminJwt = true;

        var result = await web.LoginAsync(FakeServer.UserName, FakeServer.Password, "Chrome", CancellationToken.None);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task DisabledAccount_Login_ShowsTheMessage()
    {
        await _app.SaveServerAsync();
        _app.Server.AccountIsOff = true;

        var result = await LoginAsync();

        Assert.Equal("This account is turned off. Ask the person who runs the server.", result.ErrorMessage);
        Assert.False(await _app.Session.IsLoggedInAsync(CancellationToken.None));
    }

    [Fact]
    public async Task DisabledAccount_WrongPassword_IsOnlyWrongPassword()
    {
        await _app.SaveServerAsync();
        _app.Server.AccountIsOff = true;

        var result = await LoginAsync("wrong");

        Assert.Equal(FakeServer.WrongPasswordMessage, result.ErrorMessage);
    }

    [Fact]
    public async Task DisabledWhileOpen_GoesToLogin_WithTheTurnedOffWords_AndTheLoginEnds()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var loginEnded = 0;
        _app.Session.LoginStateChanged += () => loginEnded++;
        _app.Server.RefreshRefusalReason = AuthReasons.AccountDisabled;
        _app.Clock.Advance(TimeSpan.FromMinutes(14)); // the access token is old: the next request refreshes

        var token = await _app.Session.GetAccessTokenAsync(CancellationToken.None);

        Assert.Null(token);
        Assert.False(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(1, loginEnded); // AppGate hears this and opens Login; BackupSmallParts hears it and the backup ends
        Assert.Equal(AuthSession.AccountTurnedOffText, _app.Session.LoggedOutNotice);
        Assert.True(LoginWatch.ShouldGoToLogin("", loggedIn: false));
    }

    [Fact]
    public async Task APasswordThatWorksAgain_ClearsTheTurnedOffNotice()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _app.Server.RefreshRefusalReason = AuthReasons.AccountDisabled;
        _app.Clock.Advance(TimeSpan.FromMinutes(14));
        await _app.Session.GetAccessTokenAsync(CancellationToken.None);
        Assert.NotNull(_app.Session.LoggedOutNotice);

        await LoginAsync();

        Assert.Null(_app.Session.LoggedOutNotice);
    }

    [Fact]
    public void TheCreateAccountScreen_IsNotSentToLogin() => Assert.False(LoginWatch.ShouldGoToLogin("create-account", loggedIn: false));

    [Fact]
    public async Task ChangePassword_OnPhone_StaysLoggedIn()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var state = new ChangePasswordState(new PasswordClient(_app.NewPageClient()))
        {
            CurrentPassword = FakeServer.Password,
            NewPassword = "a brand new password",
            RepeatPassword = "a brand new password",
        };

        await state.SubmitAsync(CancellationToken.None);

        Assert.Equal(ChangePasswordState.DoneText, state.Done);
        Assert.Equal(1, _app.Server.PasswordChanges);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(0, _app.Server.LogoutCalls);
        Assert.Equal("a brand new password", _app.Server.CurrentPassword);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrent_ShowsTheServersWords()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var state = new ChangePasswordState(new PasswordClient(_app.NewPageClient()))
        {
            CurrentPassword = "not my password",
            NewPassword = "a brand new password",
            RepeatPassword = "a brand new password",
        };

        await state.SubmitAsync(CancellationToken.None);

        Assert.Equal("The current password is not right.", state.CurrentError);
        Assert.Null(state.Done);
        Assert.Equal(0, _app.Server.PasswordChanges);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
    }

    [Fact]
    public void BackOnForgotPassword_GoesToLogin() =>
        Assert.Equal(BackAction.GoToLogin, BackButtonRules.Decide(new BackSituation("forgot-password", false, null)));

    [Fact]
    public void TheForgotPasswordScreen_IsNotSentToLogin() => Assert.False(LoginWatch.ShouldGoToLogin("forgot-password", loggedIn: false));

    [Fact]
    public void BackOnChangePassword_GoesToSettings_AndBackOnCreateAccount_GoesToConnect()
    {
        Assert.Equal(BackAction.GoToSettings, BackButtonRules.Decide(new BackSituation("change-password", false, null)));
        Assert.Equal(BackAction.GoToConnect, BackButtonRules.Decide(new BackSituation("create-account", false, null)));
    }
}
