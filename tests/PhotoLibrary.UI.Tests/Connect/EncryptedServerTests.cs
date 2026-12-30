using System.Net;
using System.Security.Cryptography;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// Task 5.4c: the phone accepts only the server whose key it saved, and after one encrypted connection it never goes back to plain HTTP. The server is a
/// pretend one (<see cref="FakeServer"/> behind <see cref="PretendTls"/>); <see cref="PinnedTlsTests"/> does the same with real encryption.
/// </summary>
public sealed class EncryptedServerTests : IDisposable
{
    private const string Plain = "http://192.168.1.20:5080/";
    private const string Https = "https://192.168.1.20:5443/";
    private const string HttpsHost = "192.168.1.20:5443";

    private readonly ConnectTestApp _app = new();
    private readonly byte[] _key = NewKey();

    public void Dispose() => _app.Dispose();

    // ---------- The key ----------

    [Fact]
    public async Task SavedKey_IsAccepted()
    {
        ServerIsEncrypted();
        await SaveEncryptedAsync();

        await _app.LoginAsync();

        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        AssertOnlyEncryptedRequests();
    }

    [Fact]
    public async Task OtherKey_IsRefused_AndNothingIsSent()
    {
        ServerIsEncrypted(NewKey());
        await SaveEncryptedAsync();

        var result = await _app.Session.LoginAsync(FakeServer.UserName, FakeServer.Password, "Phone", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.NotEmpty(_app.Server.Handshakes); // the phone did look
        Assert.Empty(_app.Server.Uris); // but no request came through: no login, not even "who are you?"
    }

    [Fact]
    public async Task OtherKey_WithTheRightServerId_IsRefused()
    {
        ServerIsEncrypted(NewKey()); // the pretend server would say the right id, but nobody asks it
        await SaveEncryptedAsync();

        Assert.Equal(TrustAnswer.DifferentServer, await _app.Trust.CheckNowAsync(CancellationToken.None));
        Assert.Empty(_app.Server.Uris);
    }

    [Fact]
    public async Task KeyThatChangesWhileTheAppIsOpen_StopsTheNextRequest()
    {
        ServerIsEncrypted();
        await SaveEncryptedAsync();
        await _app.LoginAsync();
        var before = _app.Server.Uris.Count;

        _app.Server.EncryptedAt[HttpsHost] = NewKey(); // another computer took over the address
        using var pages = _app.NewPageClient();

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => pages.GetAsync("api/v1/test"));
        Assert.Equal(before, _app.Server.Uris.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(91)] // the right size, but not the start of a P-256 key
    [InlineData(92)]
    public void StrangeKeys_AreNeverTheSame(int length)
    {
        var strange = new byte[length];

        Assert.False(ServerKeyPin.IsUsable(strange));
        Assert.False(ServerKeyPin.IsSame(Convert.ToBase64String(strange), strange)); // not even with itself
    }

    [Fact]
    public void NoKey_OrADamagedSavedKey_IsNeverTheSame()
    {
        Assert.True(ServerKeyPin.IsSame(Convert.ToBase64String(_key), _key));
        Assert.False(ServerKeyPin.IsSame(Convert.ToBase64String(_key), null));
        Assert.False(ServerKeyPin.IsSame("", _key));
        Assert.False(ServerKeyPin.IsSame("not base64!", _key));
        Assert.False(ServerKeyPin.IsSame(Convert.ToBase64String(_key)[..^4], _key));

        var oneBit = (byte[])_key.Clone();
        oneBit[^1] ^= 1;
        Assert.False(ServerKeyPin.IsSame(Convert.ToBase64String(_key), oneBit));
    }

    // ---------- Never back to plain HTTP ----------

    [Fact]
    public async Task EncryptedServer_NeverGetsPlainHttp()
    {
        ServerIsEncrypted();
        await SaveEncryptedAsync();

        // Every way to save a plain address for this server is refused, and the saved server stays.
        var plain = new SavedServer(new Uri(Plain), FakeServer.DefaultServerId, "Home PC", Convert.ToBase64String(_key));
        await Assert.ThrowsAsync<EncryptedOnlyException>(() => _app.Connection.SaveAsync(plain, CancellationToken.None));
        await Assert.ThrowsAsync<EncryptedOnlyException>(() => _app.Connection.SaveAsync(plain, CancellationToken.None, keyWasChecked: true));
        await Assert.ThrowsAsync<EncryptedOnlyException>(() => _app.Connection.SaveAsync(plain with { Encrypted = true }, CancellationToken.None));
        Assert.False(await _app.Connection.MoveAsync(_app.Connection.Current!, new Uri("http://192.168.1.77:5080/"), CancellationToken.None));
        await _app.Connection.PutBackAsync(plain, CancellationToken.None);

        Assert.Equal(Https, _app.Connection.Address!.AbsoluteUri);
        Assert.Equal(Https, _app.ServerStore.Saved!.Address.AbsoluteUri);
    }

    [Fact]
    public async Task RequestWithThePlainAddress_IsRefusedBeforeSending()
    {
        ServerIsEncrypted();
        await SaveEncryptedAsync();
        await _app.LoginAsync();
        using var client = _app.NewPageClient();

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(Plain + "api/v1/test"));

        AssertOnlyEncryptedRequests();
    }

    [Fact]
    public async Task RequestOnItsWay_WhenTheServerBecomesEncrypted_IsNotSentPlain()
    {
        await _app.SaveServerAsync();
        await _app.LoginAsync();
        ServerIsEncrypted();
        _app.Trust.Reset();
        var gate = new TaskCompletionSource();
        _app.Server.InfoAnswer = async _ =>
        {
            await gate.Task;
            _app.Server.InfoAnswer = null;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        };
        using var pages = _app.NewPageClient();
        var request = pages.GetAsync("api/v1/test");
        await Task.Delay(50);

        await SaveEncryptedAsync();
        gate.SetResult();
        try
        {
            await request;
        }
        catch (HttpRequestException)
        {
            // Not sent at all is fine too. What counts is the next line.
        }

        Assert.DoesNotContain(_app.Server.Uris, uri => uri.AbsolutePath == "/api/v1/test" && uri.Scheme == "http");
    }

    [Fact]
    public async Task MarkSurvivesLogOutAndChangeServer()
    {
        ServerIsEncrypted();
        await SaveEncryptedAsync();
        await _app.LoginAsync();

        await _app.Session.LogoutAsync(CancellationToken.None);
        await _app.Connection.ForgetAsync(CancellationToken.None);
        await _app.SaveServerAsync("http://192.168.1.99:5080/", ConnectTestApp.OtherServerId); // another server for a while

        await Assert.ThrowsAsync<EncryptedOnlyException>(() => _app.SaveServerAsync(Plain));

        // The person types the old plain address: the app goes to the encrypted port by itself.
        var found = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);
        Assert.Equal(Https, found.Address!.AbsoluteUri);
        Assert.False(found.KeyIsNew);
    }

    [Fact]
    public async Task RedirectToHttp_IsRefused()
    {
        ServerIsEncrypted();
        await SaveEncryptedAsync();
        Assert.Equal(TrustAnswer.Verified, await _app.Trust.CheckNowAsync(CancellationToken.None));
        _app.Server.InfoAnswer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new Uri(Plain) } });
        using var client = _app.NewClient();

        var problem = await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAsync("api/v1/server/info"));

        Assert.Contains("does not follow", problem.Message);
        AssertOnlyEncryptedRequests();
    }

    [Fact]
    public async Task OldSavedServer_IsReadWithoutTheMark()
    {
        _app.ServerStore.Saved = new SavedServer(new Uri(Plain), FakeServer.DefaultServerId, "Home PC", Convert.ToBase64String(_key)); // as 0.5.0 saved it

        await _app.Connection.LoadAsync(CancellationToken.None);

        Assert.Equal(Plain, _app.Connection.Address!.AbsoluteUri);
        Assert.False(_app.Connection.Current!.Encrypted);
        await _app.LoginAsync(); // and it works as before
    }

    [Fact]
    public async Task PlainAddressOfAMarkedServer_InTheStore_IsNotUsed()
    {
        // Cannot happen (address and mark are written in one step). If it ever does, the app asks the person to connect again and sends nothing.
        await SaveEncryptedAsync();
        _app.ServerStore.Saved = new SavedServer(new Uri(Plain), FakeServer.DefaultServerId, "Home PC");

        await _app.Connection.LoadAsync(CancellationToken.None);

        Assert.Null(_app.Connection.Current);
    }

    [Fact]
    public async Task HttpsWithANormalCertificate_WorksAsBefore()
    {
        await _app.SaveServerAsync("https://photos.example.com/"); // a server behind an internet name: Android checks the certificate

        await _app.LoginAsync();

        Assert.Empty(_app.Server.Handshakes); // our own key check was not used
        Assert.Null(_app.Connection.Current!.Pin);
    }

    // ---------- Typed address ----------

    [Fact]
    public async Task TypedAddress_UsesTheEncryptedPortAtOnce_AndRemembersThatNobodyCheckedTheKey()
    {
        ServerIsEncrypted();

        var found = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);
        await _app.Switcher.ChooseAsync(found, CancellationToken.None);
        await _app.LoginAsync();

        var saved = _app.ServerStore.Saved!;
        Assert.Equal(Https, saved.Address.AbsoluteUri);
        Assert.Equal(Convert.ToBase64String(_key), saved.Pin);
        Assert.True(saved.KeyFromFirstContact);
        Assert.Equal(["/api/v1/server/info"], PlainPaths()); // only "who are you?" went over plain HTTP
    }

    [Fact]
    public async Task TypedHttpsAddress_OfTheHomeServer_IsConnected()
    {
        ServerIsEncrypted();

        var found = await _app.Connector.ConnectAsync("https://192.168.1.20", CancellationToken.None); // no port: 5443

        Assert.True(found.Succeeded, found.Message);
        Assert.Equal(Https, found.Address!.AbsoluteUri);
        Assert.True(found.KeyIsNew);
        Assert.Empty(PlainPaths());
    }

    [Fact]
    public async Task TypedAddress_WhenTheEncryptedPortIsBlocked_StaysOnHttp()
    {
        ServerIsEncrypted();
        _app.Server.UnreachableHosts.Add(HttpsHost);

        var found = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.True(found.Succeeded);
        Assert.Equal(Plain, found.Address!.AbsoluteUri);
    }

    [Fact]
    public async Task TypedAddress_OfAMarkedServer_WithoutEncryption_IsRefused()
    {
        await SaveEncryptedAsync();
        _app.Server.HttpsPort = null; // the server answers plain only, or it is a stranger with a copied id

        var found = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);

        Assert.Equal(ConnectProblem.NotEncryptedAnyMore, found.Problem);
        Assert.Equal("This server used an encrypted connection before. It does not answer with one now.", found.Message);
        Assert.Equal(["/api/v1/server/info"], PlainPaths());
    }

    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("https://192.168.1.20:5443")]
    public async Task TypedAddress_OfAKnownServerWithAnotherKey_IsRefused(string typed)
    {
        await SaveEncryptedAsync();
        ServerIsEncrypted(NewKey());

        var found = await _app.Connector.ConnectAsync(typed, CancellationToken.None);

        Assert.Equal(ConnectProblem.WrongKey, found.Problem);
        Assert.Equal(ConnectTexts.WrongKey, found.Message);
    }

    [Fact]
    public async Task TypedAddress_WithTheKeyKnownFromTheLogin_KeepsTheLogin()
    {
        ServerIsEncrypted();
        _app.ServerStore.Saved = new SavedServer(new Uri(Plain), FakeServer.DefaultServerId, "Home PC", Convert.ToBase64String(_key));
        await _app.Connection.LoadAsync(CancellationToken.None);
        await _app.LoginAsync();

        var found = await _app.Connector.ConnectAsync("192.168.1.20", CancellationToken.None);
        var outcome = await _app.Switcher.ChooseAsync(found, CancellationToken.None);

        Assert.Equal(ChooseOutcome.SameServerNewAddress, outcome);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.True(_app.ServerStore.Saved!.Encrypted);
        Assert.False(_app.ServerStore.Saved.KeyFromFirstContact); // this key was known before
    }

    [Fact]
    public async Task InternetAddressWithAnUnknownCertificate_IsNeverAFirstContact()
    {
        _app.Server.EncryptedAt["203.0.113.9"] = _key; // port 443 is not written in an address

        var found = await _app.Connector.ConnectAsync("https://203.0.113.9", CancellationToken.None);

        Assert.Equal(ConnectProblem.CertificateNotTrusted, found.Problem);
        Assert.Empty(_app.Server.Uris);
        Assert.Empty(_app.Server.Handshakes);
    }

    // ---------- An old QR code ----------

    [Fact]
    public async Task OldQrCodeOfAnEncryptedServer_DoesNotGoBackToHttp()
    {
        ServerIsEncrypted();
        await SaveEncryptedAsync();
        _app.ExpectPairingCode();

        var result = await _app.Pairing.PairAsync(ConnectTestApp.QrText(), "Phone", confirmed: true, CancellationToken.None);

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        Assert.Equal(Https, _app.ServerStore.Saved!.Address.AbsoluteUri);
        Assert.Equal(["/api/v1/server/info"], PlainPaths());
    }

    [Fact]
    public async Task OldQrCodeOfAnEncryptedServer_ThatAnswersPlainOnly_SendsNoCode()
    {
        await SaveEncryptedAsync();
        _app.Server.HttpsPort = null;
        _app.ExpectPairingCode();

        var result = await _app.Pairing.PairAsync(ConnectTestApp.QrText(), "Phone", confirmed: true, CancellationToken.None);

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome);
        Assert.Equal(ConnectTexts.NotEncryptedAnyMore, result.Message);
        Assert.Equal(["/api/v1/server/info"], PlainPaths());
        Assert.Equal(Https, _app.ServerStore.Saved!.Address.AbsoluteUri);
    }

    [Fact]
    public async Task RefusedCode_AfterTheServerBecameEncrypted_DoesNotPutThePlainAddressBack()
    {
        await _app.SaveServerAsync(Plain);
        await _app.LoginAsync();
        ServerIsEncrypted(); // the server was updated meanwhile

        var result = await _app.Pairing.PairAsync(ConnectTestApp.QrText(), "Phone", confirmed: true, CancellationToken.None); // the server knows no such code

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(Https, _app.ServerStore.Saved!.Address.AbsoluteUri);
    }

    // ---------- helpers ----------

    private void ServerIsEncrypted(byte[]? key = null)
    {
        _app.Server.HttpsPort = 5443;
        _app.Server.EncryptedAt[HttpsHost] = key ?? _key;
    }

    private Task SaveEncryptedAsync() => _app.Connection.SaveAsync(
        new SavedServer(new Uri(Https), FakeServer.DefaultServerId, "Home PC", Convert.ToBase64String(_key), Encrypted: true), CancellationToken.None);

    private void AssertOnlyEncryptedRequests()
    {
        Assert.NotEmpty(_app.Server.Uris);
        Assert.All(_app.Server.Uris, uri => Assert.Equal("https", uri.Scheme));
    }

    /// <summary>What went over plain HTTP, each path once.</summary>
    private string[] PlainPaths() => [.. _app.Server.Uris.Where(uri => uri.Scheme == "http").Select(uri => uri.AbsolutePath).Distinct()];

    private static byte[] NewKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportSubjectPublicKeyInfo();
    }
}
