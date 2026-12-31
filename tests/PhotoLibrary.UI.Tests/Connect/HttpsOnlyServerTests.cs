using System.Security.Cryptography;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// HTTPS only (version 0.6): the release app begins only with an encrypted connection, and sends nothing private over plain HTTP to a server that
/// accepts only encrypted ones. Here the app is as strict as the release app (<see cref="ConnectTestApp.AllowPlain"/> is off).
/// </summary>
public sealed class HttpsOnlyServerTests : IAsyncLifetime
{
    private const string Https = "https://192.168.1.20:5443/";
    private const string HttpsHost = "192.168.1.20:5443";

    private FinderTestApp _app = null!;
    private EncryptionMove? _move;
    private bool _backupRuns;

    // The phone as an old app left it: logged in over plain HTTP, without the server's key.
    public async Task InitializeAsync()
    {
        _app = await FinderTestApp.StartAsync();
        await _app.App.Connection.SaveAsync(_app.Saved with { PublicKey = null }, CancellationToken.None);
    }

    public Task DisposeAsync()
    {
        _move?.Dispose();
        _app.Dispose();
        return Task.CompletedTask;
    }

    private FakeServer Server => _app.Server;

    private void UpdateApp()
    {
        _app.App.AllowPlain = false;
        _move = new EncryptionMove(
            _app.App.Connection, _app.App.Trust, _app.App.Connector, _app.Watch, () => _backupRuns, _app.App.Clock, _ => { });
        _app.App.Trust.Reset();
    }

    private void UpdateServer(bool httpsAnswers = true)
    {
        Server.HttpsPort = 5443;
        Server.HttpsOnly = true;
        if (httpsAnswers)
        {
            Server.EncryptedAt[HttpsHost] = Server.PublicKey!;
        }
    }

    private IEnumerable<string> PrivatePlainRequests(int from) =>
        Server.Uris.Skip(from).Where(uri => uri.Scheme == "http" && uri.AbsolutePath != "/api/v1/server/info").Select(uri => uri.AbsolutePath);

    [Fact]
    public async Task FirstRequestAfterTheUpdate_MovesFirst_AndNothingPrivateGoesPlain()
    {
        UpdateServer();
        UpdateApp();
        _backupRuns = true; // a running backup does not hold the move back: it could send nothing anyway
        var before = Server.Uris.Count;

        using var pages = _app.App.NewPageClient();
        using var answer = await pages.GetAsync("api/v1/test");
        await _move!.LastTry;

        Assert.True(answer.IsSuccessStatusCode);
        Assert.Empty(PrivatePlainRequests(before));
        Assert.Equal(Https, _app.Saved.Address.AbsoluteUri);
        Assert.Equal(Convert.ToBase64String(Server.PublicKey!), _app.Saved.PublicKey);
        Assert.True(_app.Saved.KeyFromFirstContact);
        Assert.True(await _app.App.Session.IsLoggedInAsync(CancellationToken.None));
    }

    [Fact]
    public async Task WhenHttpsDoesNotAnswer_NothingPrivateIsSent_AndTheLoginStays()
    {
        UpdateServer(httpsAnswers: false);
        UpdateApp();
        var before = Server.Uris.Count;

        using var pages = _app.App.NewPageClient();
        using var answer = await pages.GetAsync("api/v1/test");

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        Assert.Contains(ServerIdentityHandler.PlainRefusedText, await answer.Content.ReadAsStringAsync());
        Assert.Empty(PrivatePlainRequests(before));
        Assert.False(_app.Saved.Encrypted);
        Assert.True(await _app.App.Session.IsLoggedInAsync(CancellationToken.None));
    }

    [Fact]
    public async Task OldServer_AnExistingLoginKeepsWorkingPlain()
    {
        UpdateApp();

        using var pages = _app.App.NewPageClient();
        using var answer = await pages.GetAsync("api/v1/test");

        Assert.True(answer.IsSuccessStatusCode);
        Assert.False(_app.Saved.Encrypted);
    }

    [Theory]
    [InlineData(true, true, false)]  // HTTPS is named but blocked
    [InlineData(false, true, true)]  // the server cannot make HTTPS now
    [InlineData(false, false, false)] // a server from before HTTPS
    public async Task TypedAddress_WithoutAWorkingHttps_IsRefused(bool portNamed, bool httpsOnly, bool cannotEncrypt)
    {
        using var fresh = new ConnectTestApp { AllowPlain = false };
        fresh.Server.HttpsPort = portNamed ? 5443 : null;
        fresh.Server.HttpsOnly = httpsOnly;

        var found = await fresh.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.Equal(ConnectProblem.NoEncryption, found.Problem);
        var expected = portNamed ? PairingTexts.NoEncryptedAnswer(new Uri(Https))
            : cannotEncrypt ? ConnectTexts.ServerCannotEncrypt
            : ConnectTexts.ServerHasNoEncryption;
        Assert.Equal(expected, found.Message);
    }

    [Fact]
    public async Task QrCodeWithoutTheKey_WhenHttpsIsBlocked_SendsNoCode()
    {
        using var fresh = new ConnectTestApp { AllowPlain = false };
        fresh.Server.HttpsPort = 5443;
        fresh.ExpectPairingCode();

        var result = await fresh.Pairing.PairAsync(ConnectTestApp.QrText(), "Phone", confirmed: true, CancellationToken.None);

        Assert.NotEqual(PairingOutcome.Paired, result.Outcome);
        Assert.All(fresh.Server.Uris, uri => Assert.Equal("/api/v1/server/info", uri.AbsolutePath));
        Assert.Null(fresh.ServerStore.Saved);
    }
}
