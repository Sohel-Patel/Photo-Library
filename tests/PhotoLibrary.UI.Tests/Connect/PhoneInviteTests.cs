using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>The whole flow after an invite QR code was scanned (task 4.6g), against the pretend server.</summary>
public sealed class PhoneInviteTests : IDisposable
{
    private readonly ConnectTestApp _app = new();

    public PhoneInviteTests()
    {
        _app.Resolver.Names["photos.example.com"] = [System.Net.IPAddress.Parse("203.0.113.5")];
    }

    public void Dispose() => _app.Dispose();

    private Task<InviteOpenResult> OpenAsync(string? text = null, bool confirmed = false) =>
        _app.Invite.OpenAsync(text ?? ConnectTestApp.InviteText(), confirmed, CancellationToken.None);

    private Task<InviteAcceptResult> CreateAsync(string name = "Anna", string password = "a good password") =>
        _app.Invite.CreateAsync(name, password, "Pixel 8", CancellationToken.None);

    [Fact]
    public async Task AGoodInvite_OpensTheCreateScreen_WithTheServersFacts()
    {
        _app.ExpectInvite();

        var result = await OpenAsync();

        Assert.Equal(InviteOutcome.Ready, result.Outcome);
        Assert.True(_app.Invite.IsOpen);
        Assert.Equal("Home PC", _app.Invite.ServerName);
        Assert.Equal(8, _app.Invite.MinPasswordLength);
        Assert.Equal(FakeServer.DefaultServerId, _app.Connection.Current!.ServerId); // the server is saved
    }

    [Fact]
    public async Task Peek_UsesUpNothing_AndNoAccountIsMadeYet()
    {
        _app.ExpectInvite();

        await OpenAsync();

        Assert.Empty(_app.Server.AcceptedAccounts);
        Assert.False(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(1, _app.Server.PeekCalls);
    }

    [Fact]
    public async Task CreatingTheAccount_LogsThePhoneIn_AsTheNewMember()
    {
        _app.ExpectInvite();
        await OpenAsync();

        var result = await CreateAsync("Anna B");

        Assert.True(result.Succeeded);
        Assert.Equal("Anna B", result.UserName);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal("Anna B", Assert.Single(_app.Server.AcceptedAccounts).UserName);
        Assert.False(_app.Invite.IsOpen); // the code is gone from memory
    }

    [Fact]
    public async Task TheInviteCode_IsOnlySentToTheServerThatHasTheRightId()
    {
        _app.ExpectInvite();
        var otherId = Guid.NewGuid();

        var result = await OpenAsync(ConnectTestApp.InviteText(id: otherId));

        Assert.Equal(InviteOutcome.ShowOnConnect, result.Outcome);
        Assert.Equal(PairingTexts.OtherServer, result.Message);
        Assert.Equal(0, _app.Server.PeekCalls);
        Assert.Null(_app.Connection.Current);
    }

    [Theory]
    [InlineData("This invite was already used.")]
    [InlineData("This invite has expired.")]
    [InlineData("This invite was cancelled.")]
    [InlineData("This invite is not valid.")]
    public async Task ADeadInvite_IsSaidOnConnect_WithTheNextStep(string words)
    {
        _app.ExpectInvite();
        var code = ConnectTestApp.InviteCode;
        _app.Server.ValidInviteCode = words.Contains("not valid", StringComparison.Ordinal) ? "another" : code;
        if (words.Contains("used", StringComparison.Ordinal)) _app.Server.UsedInviteCodes.Add(code);
        if (words.Contains("expired", StringComparison.Ordinal)) _app.Server.ExpiredInviteCodes.Add(code);
        if (words.Contains("cancelled", StringComparison.Ordinal)) _app.Server.CancelledInviteCodes.Add(code);

        var result = await OpenAsync();

        Assert.Equal(InviteOutcome.ShowOnConnect, result.Outcome);
        Assert.Equal($"{words} {InviteTexts.AskForNewInvite}", result.Message);
        Assert.False(_app.Invite.IsOpen);
    }

    [Fact]
    public async Task TooManyTries_AreSaidCalmly_NotAsABadInvite()
    {
        _app.ExpectInvite();
        _app.Server.TooManyInviteTries = true;

        var result = await OpenAsync();

        Assert.Equal(InviteTexts.TooManyTries, result.Message);
        Assert.DoesNotContain("SERVER WORDS", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NameTaken_SaysSoAtTheNameField_AndTheInviteStaysOpen()
    {
        _app.ExpectInvite();
        _app.Server.TakenNames.Add("anna");
        await OpenAsync();

        var result = await CreateAsync("Anna");

        Assert.Equal(InviteProblem.BadFields, result.Problem);
        Assert.Equal("This name is already used.", result.NameError);
        Assert.Null(result.PasswordError);
        Assert.True(_app.Invite.IsOpen);
        Assert.False(await _app.Session.IsLoggedInAsync(CancellationToken.None));

        var again = await CreateAsync("Anna 2"); // the same invite works with another name
        Assert.True(again.Succeeded);
    }

    [Fact]
    public async Task ShortPassword_SaysSoAtThePasswordField()
    {
        _app.ExpectInvite();
        await OpenAsync();

        var result = await CreateAsync("Anna", "short");

        Assert.Equal(InviteProblem.BadFields, result.Problem);
        Assert.Equal("The password must be at least 8 characters.", result.PasswordError);
    }

    [Fact]
    public async Task TheInviteDiesBetweenPeekAndCreate_TheScreenGetsTheServersWords()
    {
        _app.ExpectInvite();
        await OpenAsync();
        _app.Server.UsedInviteCodes.Add(ConnectTestApp.InviteCode); // somebody else used it meanwhile

        var result = await CreateAsync();

        Assert.Equal(InviteProblem.Refused, result.Problem);
        Assert.Equal("This invite was already used.", result.Message);
        Assert.False(_app.Invite.IsOpen);
    }

    [Fact]
    public async Task LoggedInAlready_AsksFirst_AndChangesNothing()
    {
        _app.ExpectInvite();
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var requestsBefore = _app.Server.Log.Count;

        var result = await OpenAsync();

        Assert.Equal(InviteOutcome.NeedsConfirmation, result.Outcome);
        Assert.Equal(InviteTexts.LoggedInQuestion, result.Message);
        Assert.All(_app.Server.Log.Skip(requestsBefore), line => Assert.Equal("GET /api/v1/server/info", line)); // only "who are you?" (no code, no token)
        Assert.Equal(0, _app.Server.PeekCalls);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(0, _app.Server.LogoutCalls);
    }

    [Fact]
    public async Task LoggedInAlready_AfterYes_TheOldLoginEndsOnlyWhenTheNewAccountIsMade()
    {
        _app.ExpectInvite();
        await _app.SaveServerAsync();
        await _app.LoginAsync();

        await OpenAsync(confirmed: true);
        Assert.Equal(0, _app.Server.LogoutCalls); // still the old login

        var result = await CreateAsync("Mum");

        Assert.True(result.Succeeded);
        Assert.Equal(1, _app.Server.LogoutCalls); // now the old device is logged out
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
    }

    [Fact]
    public async Task LoggedInAlready_ALeftScreen_KeepsTheOldLoginAndAddress()
    {
        _app.ExpectInvite();
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        await OpenAsync(ConnectTestApp.InviteText("http://192.168.1.99:5080"), confirmed: true);
        Assert.Equal("192.168.1.99:5080", _app.Connection.Current!.Address.Authority); // same server, new address

        await _app.Invite.AbandonAsync(CancellationToken.None);

        Assert.Equal("192.168.1.20:5080", _app.Connection.Current!.Address.Authority);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(0, _app.Server.LogoutCalls);
    }

    [Fact]
    public async Task NotAnInvite_IsRefusedAndNothingIsSent()
    {
        var result = await OpenAsync("hello world");

        Assert.Equal(InviteOutcome.ShowOnConnect, result.Outcome);
        Assert.Equal(InviteTexts.NotAnInvite, result.Message);
        Assert.Empty(_app.Server.Log);
    }

    [Fact]
    public async Task PublicPlainHttp_IsRefusedBeforeAnythingIsSent()
    {
        _app.ExpectInvite();

        var result = await OpenAsync(ConnectTestApp.InviteText("http://8.8.8.8:5080"));

        Assert.Equal(InviteOutcome.ShowOnConnect, result.Outcome);
        Assert.StartsWith("Plain http only works on your home network", result.Message, StringComparison.Ordinal);
        Assert.Empty(_app.Server.Log);
    }

    [Fact]
    public async Task ServerOff_SaysCannotReach()
    {
        _app.ExpectInvite();
        _app.Server.IsDown = true;

        var result = await OpenAsync();

        Assert.Equal(InviteOutcome.ShowOnConnect, result.Outcome);
        Assert.Contains("Cannot reach", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheCodeAndThePassword_AreNotInAnyMessage()
    {
        _app.ExpectInvite();
        _app.Server.TakenNames.Add("anna");
        await OpenAsync();

        var result = await CreateAsync("Anna", "my secret password");

        Assert.DoesNotContain(ConnectTestApp.InviteCode, result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("my secret password", result.ToString(), StringComparison.Ordinal);
    }
}
