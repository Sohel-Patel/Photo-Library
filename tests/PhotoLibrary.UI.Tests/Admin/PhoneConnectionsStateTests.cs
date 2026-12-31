using PhotoLibrary.UI.Admin;

namespace PhotoLibrary.UI.Tests.Admin;

/// <summary>Task 5.4: "Phone connections" on the Users page, and the security warnings on the Users and Report pages.</summary>
public sealed class PhoneConnectionsStateTests
{
    private static readonly CancellationToken Never = CancellationToken.None;
    private readonly AdminStub _server = new();
    private readonly AdminClient _client;
    private readonly PhoneConnectionsState _state;

    public PhoneConnectionsStateTests()
    {
        _client = new AdminClient(new HttpClient(_server) { BaseAddress = new Uri("http://server.test/") });
        _state = new PhoneConnectionsState(_client);
    }

    [Fact]
    public async Task UsersPage_NamesThePhonesThatNeedTheUpdate_AndTheSecureAddress()
    {
        await _state.LoadAsync(Never);

        Assert.Equal("Ben", Assert.Single(_state.Current!.PhonesToUpdate).UserName);
        Assert.Equal("https://192.168.1.20:5443/", Assert.Single(_state.Current.WebAddresses));
        Assert.Equal(["GET /api/v1/admin/encryption"], _server.Log); // the page only reads: there is nothing to switch
    }

    [Fact]
    public async Task AServerThatCannotBeRead_ShowsNoPart()
    {
        _server.IsDown = true;

        await _state.LoadAsync(Never);

        Assert.Null(_state.Current);
    }

    [Fact]
    public async Task Report_WarnsWhenHttpsIsOff()
    {
        _server.Warnings = ["No phone can connect. Another program uses port 5443."];
        var warnings = new SecurityWarningsState(_client);

        await warnings.LoadAsync(Never);

        Assert.Equal(_server.Warnings, warnings.Warnings);
        Assert.Null(warnings.NewKeyWarning); // no button: this one goes away when its cause is gone
    }

    [Fact]
    public async Task OnlyTheNewKeyWarningCanBeClosed_TheOthersStay()
    {
        _server.Warnings = ["No phone can connect.", "This server has a new security key."];
        _server.NewKeyWarning = "This server has a new security key.";
        var warnings = new SecurityWarningsState(_client);
        await warnings.LoadAsync(Never);

        await warnings.CloseNewKeyWarningAsync(Never);

        Assert.Equal(["No phone can connect."], warnings.Warnings);
        Assert.Contains("connect every phone again", SecurityWarningsState.CloseText, StringComparison.Ordinal);
    }
}
