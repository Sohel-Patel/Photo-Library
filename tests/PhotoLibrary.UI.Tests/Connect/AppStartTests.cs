using System.Net;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Which screen the app starts on.</summary>
public sealed class AppStartTests : IDisposable
{
    private readonly ConnectTestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task NoSavedServer_StartsOnConnect()
    {
        var decision = await _app.Start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Connect, decision.Page);
        Assert.Null(decision.Notice);
    }

    [Fact]
    public async Task SavedServerWithoutLogin_StartsOnLogin()
    {
        await _app.SaveServerAsync();

        var decision = await _app.Start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Login, decision.Page);
    }

    [Fact]
    public async Task ServerSavedInAnEarlierRun_IsReadFromTheStoreAtStart()
    {
        // A new app start: the connection object is empty, the store has the server from before.
        _app.ServerStore.Saved = new SavedServer(new Uri(ConnectTestApp.HomeAddress), FakeServer.DefaultServerId, "Home PC");

        var decision = await _app.Start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Login, decision.Page);
        Assert.Equal(ConnectTestApp.HomeAddress, _app.Connection.Address?.AbsoluteUri);
    }

    [Fact]
    public async Task SavedServerAndLogin_StartsOnHome()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();

        var decision = await _app.Start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Home, decision.Page);
        Assert.True(decision.ServerReachable);
    }

    [Fact]
    public async Task SavedLoginWhileServerIsOff_StaysLoggedIn()
    {
        // The phone is away from home. It must look like "the server is off", not like a logout.
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _app.Server.IsDown = true;

        var decision = await _app.Start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Home, decision.Page);
        Assert.False(decision.ServerReachable);
        Assert.NotNull(_app.TokenStore.Tokens);
    }

    [Fact]
    public async Task DifferentServerAtTheSavedAddress_GetsNoTokens()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _app.Server.ServerId = ConnectTestApp.OtherServerId; // another server answers at the saved address
        var tokenRequestsBefore = _app.Server.RequestsWithToken;

        var decision = await _app.Start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Connect, decision.Page);
        Assert.Contains("not the one you logged in to", decision.Notice);
        Assert.Equal(tokenRequestsBefore, _app.Server.RequestsWithToken); // no token was shown to it
    }

    [Fact]
    public async Task AddressThatIsNotAPhotoLibraryServerAnyMore_StartsOnConnect()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        _app.Server.InfoAnswer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>router login</html>"),
        });
        var tokenRequestsBefore = _app.Server.RequestsWithToken;

        var decision = await _app.Start.DecideAsync(CancellationToken.None);

        Assert.Equal(StartPage.Connect, decision.Page);
        Assert.Equal(tokenRequestsBefore, _app.Server.RequestsWithToken);
    }
}
