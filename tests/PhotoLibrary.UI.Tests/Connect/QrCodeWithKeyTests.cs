using System.Security.Cryptography;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Task 5.4e: the QR code holds the server's key, and the one-time code goes only to a server with this key, only encrypted.</summary>
public sealed class QrCodeWithKeyTests : IDisposable
{
    private const string Https = "https://192.168.1.20:5443/";
    private const string HttpsHost = "192.168.1.20:5443";
    private const string PlainHost = "192.168.1.20:5080";

    private readonly ConnectTestApp _app = new();
    private readonly byte[] _key = NewKey();

    public QrCodeWithKeyTests()
    {
        _app.Server.EncryptedAt[HttpsHost] = _key;
        _app.Server.HttpsPort = 5443;
        _app.ExpectPairingCode();
        _app.ExpectInvite();
    }

    public void Dispose() => _app.Dispose();

    private static byte[] NewKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportSubjectPublicKeyInfo();
    }

    private static string KeyAddress(byte[] key, int port = 5443) => ServerKeyInLink.BuildAddress(key, port);

    private string Qr(byte[]? key = null) => ConnectTestApp.QrText(also: KeyAddress(key ?? _key));

    private Task<PairingResult> PairAsync(string qr, bool confirmed = false) => _app.Pairing.PairAsync(qr, "Phone", confirmed, CancellationToken.None);

    private void AssertNothingPlain() => Assert.All(_app.Server.Uris, uri => Assert.Equal("https", uri.Scheme));

    private void AssertTheCodeWasNotSent() => Assert.DoesNotContain(_app.Server.Uris, uri => uri.AbsolutePath.Contains("pair") || uri.AbsolutePath.Contains("invite"));

    private async Task UseEncryptedAsync(byte[] key, bool firstContact = false) =>
        await _app.Connection.SaveAsync(
            new SavedServer(new Uri(Https), FakeServer.DefaultServerId, "Home PC", Convert.ToBase64String(key), Encrypted: true, KeyFromFirstContact: firstContact),
            CancellationToken.None);

    // ---------- Reading ----------

    [Fact]
    public void TheKeyIsTakenOutOfTheAddresses()
    {
        var link = PairingLink.Parse(ConnectTestApp.QrText(also: ["http://10.0.0.5:5080", KeyAddress(_key, 7443)])).Link!;

        Assert.Equal(2, link.Addresses.Count);
        Assert.Equal(new KeyInLink(ServerKeyInLink.Fingerprint(_key), 7443), link.Key);
        Assert.Null(PairingLink.Parse(ConnectTestApp.QrText()).Link!.Key);
    }

    [Fact]
    public void DamagedKey_TheWholeCodeIsRefused()
    {
        var good = KeyAddress(_key);
        string[] damaged =
        [
            good.Replace("https://", "http://"),
            good.Replace("k-", "x-"),
            good.Replace("k-", "k-a"),
            good.Replace(".photolibrary.invalid", "1.photolibrary.invalid"),
            "https://photolibrary.photolibrary.invalid:5443",
            "https://k-.photolibrary.invalid:5443",
        ];

        Assert.All(damaged, key => Assert.False(PairingLink.Parse(ConnectTestApp.QrText(also: key)).IsValid, key));
        Assert.False(PairingLink.Parse(ConnectTestApp.QrText(also: [good, KeyAddress(NewKey())])).IsValid); // two keys
        Assert.False(PairingLink.Parse(ConnectTestApp.QrText(address: good)).IsValid); // no real address first
    }

    [Fact]
    public void Fingerprint_IsSha256InBase32()
    {
        // SHA-256 of nothing is e3b0c442...b855; its base32 is known.
        Assert.Equal("4oymiquy7qobjgx36tejs35zeqt24qpemsnzgtfeswmrw6csxbkq", ServerKeyInLink.Fingerprint([]));
    }

    // ---------- Pairing ----------

    [Fact]
    public async Task KeyInTheQrCode_IsCheckedBeforeTheCodeIsSent()
    {
        var result = await PairAsync(Qr());

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        var saved = _app.Connection.Current!;
        Assert.Equal(Https, saved.Address.AbsoluteUri);
        Assert.True(saved.Encrypted);
        Assert.False(saved.KeyFromFirstContact); // the QR code checked it: no note in Settings
        AssertNothingPlain(); // not even "who are you?"
    }

    [Fact]
    public async Task WrongKey_TheCodeIsNotSent()
    {
        var result = await PairAsync(Qr(NewKey()));

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome);
        Assert.Equal(PairingTexts.WrongKey, result.Message);
        Assert.Empty(_app.Server.Uris); // no request at all
        Assert.Null(_app.Connection.Current);
    }

    [Fact]
    public async Task EncryptedPortDoesNotAnswer_TheCodeIsNotSentOverHttp()
    {
        _app.Server.UnreachableHosts.Add(HttpsHost); // a firewall, or somebody who blocks it

        var result = await PairAsync(Qr());

        Assert.Equal(PairingTexts.NoEncryptedAnswer(new Uri(Https)), result.Message);
        Assert.Empty(_app.Server.Uris);
    }

    [Fact]
    public async Task OldQrCode_StillWorksInTheNewApp()
    {
        _app.Server.EncryptedAt.Clear();
        _app.Server.HttpsPort = null; // an old server

        var result = await PairAsync(ConnectTestApp.QrText());

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        Assert.Equal(ConnectTestApp.HomeAddress, _app.Connection.Address!.AbsoluteUri);
    }

    [Fact]
    public async Task OldQrCodeOfAnEncryptedServer_DoesNotGoBackToHttp()
    {
        await UseEncryptedAsync(_key);
        _app.Server.EncryptedAt.Clear();
        _app.Server.HttpsPort = null;

        var result = await PairAsync(ConnectTestApp.QrText());

        Assert.Equal(PairingOutcome.ShowOnConnect, result.Outcome);
        AssertTheCodeWasNotSent();
        Assert.Equal(Https, _app.Connection.Address!.AbsoluteUri);
    }

    [Fact]
    public async Task PageOpenedWithHttps_ItsAddressInTheCodeWorksToo()
    {
        var result = await PairAsync(ConnectTestApp.QrText(address: "https://192.168.1.20:5443", also: KeyAddress(_key)));

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        AssertNothingPlain();
    }

    [Fact]
    public async Task ScanningTheSameKeyAgain_TakesTheNoteAway_AndKeepsTheLogin()
    {
        await UseEncryptedAsync(_key, firstContact: true);
        await _app.LoginAsync();

        Assert.Equal(PairingQuestion.SameServer, (await PairAsync(Qr())).Question);
        Assert.Equal(PairingOutcome.Paired, (await PairAsync(Qr(), confirmed: true)).Outcome);

        Assert.False(_app.Connection.Current!.KeyFromFirstContact);
        Assert.True(await _app.Session.IsLoggedInAsync(CancellationToken.None));
    }

    // ---------- A really new key ----------

    [Fact]
    public async Task NewKeyByQrCode_AsksFirst_ThenLogsInAgain()
    {
        await UseEncryptedAsync(NewKey()); // the key from before the server lost its key file
        var changes = _app.ServerStore.Saved;

        var asked = await PairAsync(Qr());
        Assert.Equal(PairingQuestion.NewKey, asked.Question);
        Assert.Equal(changes, _app.ServerStore.Saved); // nothing changed yet
        AssertTheCodeWasNotSent();

        var result = await PairAsync(Qr(), confirmed: true);

        Assert.Equal(PairingOutcome.Paired, result.Outcome);
        Assert.Equal(Convert.ToBase64String(_key), _app.Connection.Current!.PublicKey);
        AssertNothingPlain();
    }

    [Fact]
    public async Task NewKeyByQrCode_TheOldLoginNeverGoesThere()
    {
        await UseEncryptedAsync(_key);
        await _app.LoginAsync();
        Assert.NotNull(_app.TokenStore.Tokens);
        var newKey = NewKey();
        _app.Server.EncryptedAt[HttpsHost] = newKey;
        _app.Server.ValidPairingCode = null; // the code does not work: the worst case, the login is gone and nothing took its place
        var withToken = _app.Server.RequestsWithToken;

        var result = await PairAsync(Qr(newKey), confirmed: true);

        Assert.Equal(PairingOutcome.GoToLogin, result.Outcome);
        Assert.Null(_app.TokenStore.Tokens);
        Assert.Equal(withToken, _app.Server.RequestsWithToken); // the server with the new key never got the old login
    }

    // ---------- Invites ----------

    [Fact]
    public async Task Invite_CreatesTheAccountOverHttps()
    {
        var opened = await _app.Invite.OpenAsync(ConnectTestApp.InviteText(also: KeyAddress(_key)), confirmed: false, CancellationToken.None);
        Assert.Equal(InviteOutcome.Ready, opened.Outcome);

        var made = await _app.Invite.CreateAsync("grandma", "a-long-password-1", "Phone", CancellationToken.None);

        Assert.True(made.Succeeded, made.Message);
        Assert.Equal(Https, _app.Connection.Address!.AbsoluteUri);
        AssertNothingPlain();
    }

    [Fact]
    public async Task Invite_WrongKey_NothingIsSent()
    {
        var opened = await _app.Invite.OpenAsync(ConnectTestApp.InviteText(also: KeyAddress(NewKey())), confirmed: false, CancellationToken.None);

        Assert.Equal(PairingTexts.WrongKey, opened.Message);
        Assert.Empty(_app.Server.Uris);
    }

    [Fact]
    public async Task Invite_WithANewKey_AsksFirst()
    {
        await UseEncryptedAsync(NewKey());

        var opened = await _app.Invite.OpenAsync(ConnectTestApp.InviteText(also: KeyAddress(_key)), confirmed: false, CancellationToken.None);

        Assert.Equal(InviteOutcome.NeedsConfirmation, opened.Outcome);
        Assert.Equal(InviteTexts.NewKeyQuestion, opened.Message);
        AssertTheCodeWasNotSent();
    }
}
