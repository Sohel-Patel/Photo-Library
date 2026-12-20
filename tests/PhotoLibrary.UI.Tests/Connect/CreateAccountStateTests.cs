using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>The rules of the "Create your account" screen (task 4.6g): mistakes are said at the right field, in plain words.</summary>
public sealed class CreateAccountStateTests : IDisposable
{
    private readonly ConnectTestApp _app = new();
    private CreateAccountState? _state;

    public void Dispose() => _app.Dispose();

    private async Task<CreateAccountState> OpenAsync()
    {
        _app.ExpectInvite();
        await _app.Invite.OpenAsync(ConnectTestApp.InviteText(), false, CancellationToken.None);
        _state = new CreateAccountState(_app.Invite, "Pixel 8");
        return _state;
    }

    private static async Task TypeAndSubmitAsync(CreateAccountState state, string name, string password, string? again = null)
    {
        state.UserName = name;
        state.Password = password;
        state.RepeatPassword = again ?? password;
        await state.SubmitAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TheScreenKnowsTheServerAndTheShortestPassword()
    {
        var state = await OpenAsync();

        Assert.Equal("Home PC", state.ServerName);
        Assert.Equal("At least 8 characters.", state.PasswordHint);
    }

    [Fact]
    public async Task EmptyName_IsSaidBeforeAnythingIsSent()
    {
        var state = await OpenAsync();

        await TypeAndSubmitAsync(state, "  ", "a good password");

        Assert.Equal(InviteTexts.NameEmpty, state.NameError);
        Assert.Empty(_app.Server.AcceptedAccounts);
    }

    [Fact]
    public async Task TwoDifferentPasswords_AreSaidBeforeAnythingIsSent()
    {
        var state = await OpenAsync();

        await TypeAndSubmitAsync(state, "Anna", "a good password", "another password");

        Assert.Equal(InviteTexts.PasswordsDiffer, state.PasswordError);
        Assert.Empty(_app.Server.AcceptedAccounts);
    }

    [Fact]
    public async Task ShortPassword_IsSaidBeforeAnythingIsSent()
    {
        var state = await OpenAsync();

        await TypeAndSubmitAsync(state, "Anna", "short");

        Assert.Equal("The password must be at least 8 characters.", state.PasswordError);
        Assert.Empty(_app.Server.AcceptedAccounts);
    }

    [Fact]
    public async Task ServerRefusesTheName_ItIsShownAtTheNameField()
    {
        var state = await OpenAsync();
        _app.Server.TakenNames.Add("anna");

        await TypeAndSubmitAsync(state, "Anna", "a good password");

        Assert.Equal("This name is already used.", state.NameError);
        Assert.Null(state.PasswordError);
        Assert.False(state.Done);
        Assert.Equal("", state.Password); // not kept
    }

    [Fact]
    public async Task AGoodTry_IsDone_AndThePasswordsAreForgotten()
    {
        var state = await OpenAsync();

        await TypeAndSubmitAsync(state, "Anna", "a good password");

        Assert.True(state.Done);
        Assert.Equal("", state.Password);
        Assert.Equal("", state.RepeatPassword);
    }

    [Fact]
    public async Task ADeadInvite_ShowsTheServersWords_AndNothingMoreCanBeSent()
    {
        var state = await OpenAsync();
        _app.Server.ExpiredInviteCodes.Add(ConnectTestApp.InviteCode);

        await TypeAndSubmitAsync(state, "Anna", "a good password");

        Assert.Equal("This invite has expired.", state.InviteProblem);
        var accepts = _app.Server.Log.Count(l => l.Contains("invites/accept", StringComparison.Ordinal));
        await TypeAndSubmitAsync(state, "Anna", "a good password");
        Assert.Equal(accepts, _app.Server.Log.Count(l => l.Contains("invites/accept", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TooManyTries_ShowsTheCalmWords_AndTheInviteStaysOpen()
    {
        var state = await OpenAsync();
        _app.Server.TooManyInviteTries = true;

        await TypeAndSubmitAsync(state, "Anna", "a good password");

        Assert.Equal(InviteTexts.TooManyTries, state.GeneralError);
        Assert.Null(state.InviteProblem);
        Assert.True(_app.Invite.IsOpen);
    }

    [Fact]
    public async Task ServerOffMidWay_SaysCannotReach_AtTheTopOfTheForm()
    {
        var state = await OpenAsync();
        _app.Server.IsDown = true;

        await TypeAndSubmitAsync(state, "Anna", "a good password");

        Assert.Equal(AuthSession.CannotReachServer, state.GeneralError);
        Assert.True(_app.Invite.IsOpen);
    }
}
