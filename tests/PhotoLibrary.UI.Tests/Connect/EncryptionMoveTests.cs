using System.Net;
using System.Security.Cryptography;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Task 5.4d: an updated phone moves by itself from the plain address of its server to the encrypted one, and stays there.</summary>
public sealed class EncryptionMoveTests : IAsyncLifetime
{
    private const string Https = "https://192.168.1.20:5443/";
    private const string HttpsHost = "192.168.1.20:5443";

    private FinderTestApp _app = null!;
    private EncryptionMove _move = null!;
    private bool _backupRuns;
    private readonly List<string> _log = [];

    public async Task InitializeAsync() => _app = await FinderTestApp.StartAsync();

    public Task DisposeAsync()
    {
        _move?.Dispose();
        _app.Dispose();
        return Task.CompletedTask;
    }

    private FakeServer Server => _app.Server;

    private void StartMoving() =>
        _move = new EncryptionMove(_app.App.Connection, _app.App.Trust, _app.App.Connector, _app.Watch, () => _backupRuns, _app.App.Clock, _log.Add);

    /// <summary>The server was updated: it names its encrypted port and answers there.</summary>
    private void ServerIsUpdated(byte[]? key = null)
    {
        Server.HttpsPort = 5443;
        Server.EncryptedAt[HttpsHost] = key ?? Server.PublicKey!;
    }

    private async Task LookAsync()
    {
        await _app.Watch.CheckNowAsync(CancellationToken.None);
        await _app.Keeper.LastQuestion;
        await _move.LastTry;
    }

    private void AssertStillPlain()
    {
        Assert.Equal(ConnectTestApp.HomeAddress, _app.Saved.Address.AbsoluteUri);
        Assert.False(_app.Saved.Encrypted);
        Assert.Empty(_app.App.ServerStore.Marks);
        Assert.Equal(ServerStatus.On, _app.Watch.Status);
    }

    [Fact]
    public async Task UpdatedPhone_MovesToHttps_AndKeepsTheLogin()
    {
        StartMoving();
        ServerIsUpdated();
        var refreshes = Server.RefreshCalls;

        await LookAsync();
        var before = Server.Uris.Count;
        using var pages = _app.App.NewPageClient();
        using var answer = await pages.GetAsync("api/v1/test");

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(Https, _app.Saved.Address.AbsoluteUri);
        Assert.True(_app.Saved.Encrypted);
        Assert.Equal(_app.Saved.PublicKey, _app.App.ServerStore.Marks[FakeServer.DefaultServerId]);
        Assert.True(await _app.App.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(refreshes, Server.RefreshCalls); // no new login, not even a new token
        Assert.Equal(ServerStatus.On, _app.Watch.Status);
        Assert.All(Server.Uris.Skip(before), uri => Assert.Equal("https", uri.Scheme));
        Assert.Equal(EncryptionTexts.Encrypted, EncryptionTexts.For(_app.Saved));
    }

    [Fact]
    public async Task PhoneWithoutAKey_GetsTheKeyFirst_ThenMoves()
    {
        await _app.App.Connection.SaveAsync(_app.Saved with { PublicKey = null }, CancellationToken.None);
        StartMoving();
        ServerIsUpdated();

        await LookAsync();
        await _move.LastTry;

        Assert.True(_app.Saved.Encrypted);
        Assert.Equal(Convert.ToBase64String(Server.PublicKey!), _app.Saved.PublicKey);
    }

    [Fact]
    public async Task OldServer_PhoneStaysOnHttp()
    {
        StartMoving();

        await LookAsync();

        AssertStillPlain();
        Assert.Empty(Server.Handshakes);
        Assert.Equal(EncryptionTexts.NotYet, EncryptionTexts.For(_app.Saved));
    }

    [Fact]
    public async Task BlockedHttpsPort_PhoneStaysOnHttp_AndIsNotOff()
    {
        StartMoving();
        Server.HttpsPort = 5443; // named, but a firewall stops it

        await LookAsync();

        AssertStillPlain();
        using var pages = _app.App.NewPageClient();
        using var answer = await pages.GetAsync("api/v1/test");
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode); // it keeps working

        ServerIsUpdated(); // the firewall was opened
        await LookAsync();
        Assert.True(_app.Saved.Encrypted);
    }

    [Fact]
    public async Task BlockedHttpsPort_IsNotAskedAtEveryRegularCheck()
    {
        StartMoving();
        Server.HttpsPort = 5443;
        await LookAsync();
        var tries = _log.Count;

        for (var i = 0; i < 5; i++)
        {
            await _app.App.Trust.CheckNowAsync(CancellationToken.None); // the regular "is it on?" question
            await _move.LastTry;
        }

        Assert.Equal(tries, _log.Count);
    }

    [Fact]
    public async Task OtherKeyAtTheEncryptedPort_PhoneDoesNotMove()
    {
        StartMoving();
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ServerIsUpdated(stranger.ExportSubjectPublicKeyInfo());

        await LookAsync();

        AssertStillPlain();
        Assert.DoesNotContain(Server.Uris, uri => uri.Scheme == "https"); // no request got through
    }

    [Fact]
    public async Task OtherServerIdAtTheEncryptedPort_PhoneDoesNotMove()
    {
        StartMoving();
        ServerIsUpdated();
        Server.ServerIdByHost[HttpsHost] = ConnectTestApp.OtherServerId;

        await LookAsync();

        AssertStillPlain();
    }

    [Fact]
    public async Task NoMoveDuringABackup()
    {
        _backupRuns = true;
        StartMoving();
        ServerIsUpdated();
        await LookAsync();
        AssertStillPlain();

        _backupRuns = false;
        await _app.App.Trust.CheckNowAsync(CancellationToken.None); // the next regular check is enough
        await _move.LastTry;

        Assert.True(_app.Saved.Encrypted);
    }

    [Fact]
    public async Task AppKilledDuringTheMove_StaysOnOneOfTheTwo()
    {
        ServerIsUpdated();
        var plain = _app.Saved;
        var encrypted = plain with { Address = new Uri(Https), Encrypted = true };

        // The store saves everything in one step (PreferencesServerStore), so after a kill there are only these two states. Both must work.
        foreach (var (saved, mark) in new[] { (plain, (string?)null), (encrypted, plain.PublicKey) })
        {
            using var next = new ConnectTestApp();
            next.Server.HttpsPort = 5443;
            next.Server.EncryptedAt[HttpsHost] = Server.PublicKey!;
            next.ServerStore.Saved = saved;
            if (mark is not null)
            {
                next.ServerStore.Marks[saved.ServerId] = mark;
            }

            await next.Connection.LoadAsync(CancellationToken.None);

            Assert.Equal(saved, next.Connection.Current);
            Assert.Equal(TrustAnswer.Verified, await next.Trust.VerifyAsync(CancellationToken.None));
        }
    }

    [Fact]
    public async Task MoveWaitsForAPlainRequestThatIsBeingSent()
    {
        var connection = _app.App.Connection;
        var request = await connection.BeginPlainRequestAsync(CancellationToken.None);
        var move = connection.EncryptAsync(_app.Saved, new Uri(Https), CancellationToken.None);
        var next = connection.BeginPlainRequestAsync(CancellationToken.None);
        await Task.Delay(50);

        Assert.False(move.IsCompleted);
        Assert.False(next.IsCompleted); // a new plain request waits at the door
        Assert.False(_app.Saved.Encrypted);

        request.Dispose();
        Assert.Equal(EncryptOutcome.Done, await move);
        (await next).Dispose();
        Assert.True(_app.Saved.Encrypted);
    }

    [Fact]
    public async Task MoveGivesUp_WhenAPlainRequestTakesTooLong_AndTheAppGoesOn()
    {
        var connection = _app.App.Connection;
        using var request = await connection.BeginPlainRequestAsync(CancellationToken.None);
        using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        Assert.Equal(EncryptOutcome.Busy, await connection.EncryptAsync(_app.Saved, new Uri(Https), limit.Token));

        Assert.False(_app.Saved.Encrypted);
        (await connection.BeginPlainRequestAsync(CancellationToken.None)).Dispose(); // the door is open again
    }

    [Fact]
    public async Task RequestThatWaitedDuringTheMove_GoesToTheEncryptedAddress()
    {
        ServerIsUpdated();
        var connection = _app.App.Connection;
        var sending = await connection.BeginPlainRequestAsync(CancellationToken.None);
        var move = connection.EncryptAsync(_app.Saved, new Uri(Https), CancellationToken.None);
        var before = Server.Uris.Count;
        using var pages = _app.App.NewPageClient();
        var request = pages.GetAsync("api/v1/test");
        await Task.Delay(50);

        sending.Dispose();
        Assert.Equal(EncryptOutcome.Done, await move);
        using var answer = await request;

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.All(Server.Uris.Skip(before), uri => Assert.Equal("https", uri.Scheme));
    }

    [Fact]
    public async Task SecondTryAfterTheMove_GoesToTheEncryptedAddress()
    {
        // The first try gets 401 over HTTP; while the app gets a new token, the phone moves. The second try must carry its token over HTTPS.
        ServerIsUpdated();
        Server.RejectNextTestRequests = 1;
        Server.RefreshGate = new TaskCompletionSource();
        using var pages = _app.App.NewPageClient();
        var request = pages.GetAsync("api/v1/test");
        while (Server.RefreshCalls == 0)
        {
            await Task.Delay(5);
        }

        var move = _app.App.Connection.EncryptAsync(_app.Saved, new Uri(Https), CancellationToken.None);
        Server.RefreshGate.SetResult();
        Assert.Equal(EncryptOutcome.Done, await move);
        using var answer = await request;

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("https", Server.Uris.Last(uri => uri.AbsolutePath == "/api/v1/test").Scheme);
    }

    [Fact]
    public async Task ServerThatThePersonChoseMeanwhile_IsNotOverwritten()
    {
        var old = _app.Saved;
        await _app.App.SaveServerAsync("http://192.168.1.99:5080/", ConnectTestApp.OtherServerId);

        Assert.Equal(EncryptOutcome.ServerChanged, await _app.App.Connection.EncryptAsync(old, new Uri(Https), CancellationToken.None));

        Assert.Equal("http://192.168.1.99:5080/", _app.Saved.Address.AbsoluteUri);
    }
}
