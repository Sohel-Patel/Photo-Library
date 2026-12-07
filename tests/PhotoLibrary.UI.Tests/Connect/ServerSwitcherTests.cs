using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Choosing a server that works: first server, same server at a new address, another server.</summary>
public sealed class ServerSwitcherTests : IDisposable
{
    private const string NewAddress = "http://192.168.1.77:5080/";

    private readonly ConnectTestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task FirstServer_IsSaved()
    {
        var found = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        var outcome = await _app.Switcher.ChooseAsync(found, CancellationToken.None);

        Assert.Equal(ChooseOutcome.SavedNewServer, outcome);
        Assert.Equal(ConnectTestApp.HomeAddress, _app.Connection.Address?.AbsoluteUri);
        Assert.Equal(FakeServer.DefaultServerId, _app.ServerStore.Saved?.ServerId); // also kept in the store, for the next start
        Assert.Equal("Home PC", _app.ServerStore.Saved?.ServerName);
    }

    [Fact]
    public async Task SameServerAtANewAddress_KeepsTheLogin()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var found = await _app.Connector.ConnectAsync("192.168.1.77", CancellationToken.None); // same pretend server, same id

        var outcome = await _app.Switcher.ChooseAsync(found, CancellationToken.None);

        Assert.Equal(ChooseOutcome.SameServerNewAddress, outcome);
        Assert.Equal(NewAddress, _app.Connection.Address?.AbsoluteUri);
        Assert.NotNull(_app.TokenStore.Tokens); // still logged in
        Assert.Equal(0, _app.Server.LogoutCalls);
    }

    [Fact]
    public async Task DifferentServer_NeedsALogoutFirst_AndChangesNothingYet()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var found = ConnectTestApp.FoundServer(NewAddress, ConnectTestApp.OtherServerId);

        var outcome = await _app.Switcher.ChooseAsync(found, CancellationToken.None);

        Assert.Equal(ChooseOutcome.NeedsLogoutFirst, outcome);
        Assert.Equal(ConnectTestApp.HomeAddress, _app.Connection.Address?.AbsoluteUri);
        Assert.NotNull(_app.TokenStore.Tokens);
    }

    [Fact]
    public async Task DifferentServer_WhenNobodyIsLoggedIn_IsJustSaved()
    {
        await _app.SaveServerAsync();
        var found = ConnectTestApp.FoundServer(NewAddress, ConnectTestApp.OtherServerId);

        var outcome = await _app.Switcher.ChooseAsync(found, CancellationToken.None);

        Assert.Equal(ChooseOutcome.SavedNewServer, outcome);
        Assert.Equal(NewAddress, _app.Connection.Address?.AbsoluteUri);
        Assert.Equal(ConnectTestApp.OtherServerId, _app.Connection.Current?.ServerId);
    }

    [Fact]
    public async Task AfterTheLogout_TheOldServerIsToldAndTheNewOneIsSaved()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        var found = ConnectTestApp.FoundServer(NewAddress, ConnectTestApp.OtherServerId);

        await _app.Switcher.SwitchAsync(found, CancellationToken.None);

        Assert.Equal(1, _app.Server.LogoutCalls); // the old server still answered with its own id: it was told
        Assert.Null(_app.TokenStore.Tokens);
        Assert.Equal(NewAddress, _app.Connection.Address?.AbsoluteUri);
        Assert.Equal(ConnectTestApp.OtherServerId, _app.ServerStore.Saved?.ServerId);
    }

    [Fact]
    public async Task OldAddressNowHasAnotherServer_GetsNoLogoutCall_AndNoToken()
    {
        // The token must not go to a server it was not made for.
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _app.Server.ServerId = ConnectTestApp.OtherServerId; // another server took over the old address
        var tokenRequestsBefore = _app.Server.RequestsWithToken;
        var found = ConnectTestApp.FoundServer(NewAddress, Guid.Parse("33333333-3333-3333-3333-333333333333"));

        await _app.Switcher.SwitchAsync(found, CancellationToken.None);

        Assert.Equal(0, _app.Server.LogoutCalls);
        Assert.Equal(tokenRequestsBefore, _app.Server.RequestsWithToken);
        Assert.Null(_app.TokenStore.Tokens); // the tokens are deleted on the phone anyway
        Assert.Equal(NewAddress, _app.Connection.Address?.AbsoluteUri);
    }

    [Fact]
    public async Task OldServerIsOff_TheTokensAreDeletedAnyway()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _app.Server.IsDown = true;
        var found = ConnectTestApp.FoundServer(NewAddress, ConnectTestApp.OtherServerId);

        await _app.Switcher.SwitchAsync(found, CancellationToken.None);

        Assert.Null(_app.TokenStore.Tokens);
        Assert.Equal(NewAddress, _app.Connection.Address?.AbsoluteUri);
    }
}
