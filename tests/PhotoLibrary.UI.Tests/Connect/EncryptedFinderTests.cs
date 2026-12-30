using System.Net;
using System.Security.Cryptography;
using System.Text;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Task 5.4d: a phone that uses its server only encrypted finds it again at a new address, and nobody else.</summary>
public sealed class EncryptedFinderTests : IAsyncLifetime
{
    private const string OldHttps = "https://192.168.1.20:5443/";
    private const string OldHost = "192.168.1.20:5443";
    private const string NewHost = "192.168.1.33:5443";

    private FinderTestApp _app = null!;

    public async Task InitializeAsync()
    {
        _app = await FinderTestApp.StartAsync();
        _app.Server.EncryptedAt[OldHost] = _app.Server.PublicKey!;
        Assert.Equal(EncryptOutcome.Done, await _app.App.Connection.EncryptAsync(_app.Saved, new Uri(OldHttps), CancellationToken.None));
        await _app.Watch.CheckNowAsync(CancellationToken.None);
        Assert.Equal(ServerStatus.On, _app.Watch.Status);
    }

    public Task DisposeAsync()
    {
        _app.Dispose();
        return Task.CompletedTask;
    }

    private PretendComputer AddEncrypted(string host = NewHost, ECDsa? key = null, Guid? id = null)
    {
        _app.Server.EncryptedAt[host] = (key ?? _app.ServerKey).ExportSubjectPublicKeyInfo();
        return _app.AddComputer(host, key, id);
    }

    private void Announce(string address = "192.168.1.33", string? tls = "5443")
    {
        List<KeyValuePair<string, byte[]?>> text = [PretendAnnouncement.Text("id", PretendAnnouncement.GoodId)];
        if (tls is not null)
        {
            text.Add(PretendAnnouncement.Text("tls", tls));
        }

        _app.Discovery.Announcements.Add(new PretendAnnouncement { Details = new AnnouncementDetails([IPAddress.Parse(address)], 5080, text) });
    }

    private void OldPlaceIsOff() => _app.Server.UnreachableHosts.Add(OldHost);

    private async Task AssertStillAtTheOldPlaceAsync()
    {
        Assert.Equal(OldHttps, _app.Saved.Address.AbsoluteUri);
        Assert.True(_app.Saved.Encrypted);
        Assert.True(await _app.App.Session.IsLoggedInAsync(CancellationToken.None));
    }

    [Fact]
    public async Task MovedServer_IsFoundByItsKey()
    {
        var plainBefore = _app.Server.Uris.Count(uri => uri.Scheme == "http");
        OldPlaceIsOff();
        AddEncrypted();
        Announce();

        await _app.SearchAsync();

        Assert.Equal($"https://{NewHost}/", _app.Saved.Address.AbsoluteUri);
        Assert.True(_app.Saved.Encrypted);
        Assert.True(await _app.App.Session.IsLoggedInAsync(CancellationToken.None));
        Assert.Equal(ServerStatus.On, _app.Watch.Status);
        Assert.Equal(plainBefore, _app.Server.Uris.Count(uri => uri.Scheme == "http")); // not one plain question
    }

    [Fact]
    public async Task ServerSeesAnotherAddressThanThePhone_IsStillFound()
    {
        // Behind a router or an emulator the server signs another address. The encrypted connection itself is the proof.
        OldPlaceIsOff();
        var server = AddEncrypted();
        server.Prove = (random, _) => Task.FromResult(server.Signed(random, IPAddress.Parse("10.0.2.15")));
        Announce();

        await _app.SearchAsync();

        Assert.Equal($"https://{NewHost}/", _app.Saved.Address.AbsoluteUri);
    }

    [Fact]
    public async Task FakeServerWithTheRightId_IsNotFound()
    {
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OldPlaceIsOff();
        var fake = AddEncrypted(key: stranger);
        Announce();

        await _app.SearchAsync();

        await AssertStillAtTheOldPlaceAsync();
        Assert.Empty(fake.Seen); // the connection ended before any request
    }

    [Fact]
    public async Task NewKey_ShowsTheBox_AndDoesNotSwitch()
    {
        using var newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OldPlaceIsOff();
        AddEncrypted(key: newKey);
        Announce();

        await _app.SearchAsync();

        await AssertStillAtTheOldPlaceAsync();
        Assert.True(_app.Saved.KeyChanged);
        Assert.True(_app.Keeper.ShowMessage);
        Assert.Equal(Convert.ToBase64String(_app.ServerKey.ExportSubjectPublicKeyInfo()), _app.Saved.PublicKey);
    }

    [Fact]
    public async Task AfterAStrangersKey_TheRealServerIsStillFound_AndTheBoxGoesAway()
    {
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OldPlaceIsOff();
        AddEncrypted("192.168.1.66:5443", stranger);
        Announce("192.168.1.66");
        await _app.SearchAsync();
        Assert.True(_app.Saved.KeyChanged);

        AddEncrypted();
        Announce();
        await _app.SearchAsync();

        Assert.Equal($"https://{NewHost}/", _app.Saved.Address.AbsoluteUri);
        Assert.False(_app.Saved.KeyChanged);
        Assert.False(_app.Keeper.ShowMessage);
    }

    [Fact]
    public async Task ServerBackAtItsOldPlace_TakesTheBoxAway()
    {
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OldPlaceIsOff();
        AddEncrypted("192.168.1.66:5443", stranger);
        Announce("192.168.1.66");
        await _app.SearchAsync();
        Assert.True(_app.Saved.KeyChanged);

        _app.Server.UnreachableHosts.Clear();
        await _app.Watch.CheckNowAsync(CancellationToken.None);

        Assert.False(_app.Saved.KeyChanged);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-5443")]
    [InlineData("5443 ")]
    [InlineData("000005443")]
    public async Task AnnouncementWithoutARealEncryptedPort_IsNotAsked(string? tls)
    {
        OldPlaceIsOff();
        var plain = _app.AddComputer("192.168.1.33:5080"); // it would prove itself over plain HTTP
        Announce(tls: tls);

        await _app.SearchAsync();

        await AssertStillAtTheOldPlaceAsync();
        Assert.Empty(plain.Seen);
        Assert.Contains(_app.Log, line => line.Contains("not encrypted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TwoRunningCopiesOfTheLibrary_NothingChanges()
    {
        OldPlaceIsOff();
        AddEncrypted();
        AddEncrypted("192.168.1.44:5443");
        Announce();
        Announce("192.168.1.44");

        await _app.SearchAsync();

        await AssertStillAtTheOldPlaceAsync();
    }

    [Fact]
    public async Task ReinstalledServerWithTheSameLibrary_JustWorks()
    {
        // The key is in the library, so the program can be installed again (or set back to its old place) without the phone noticing.
        _app.Server.IsDown = true;
        await _app.Watch.CheckNowAsync(CancellationToken.None);
        Assert.Equal(ServerStatus.Off, _app.Watch.Status);

        _app.Server.IsDown = false;
        await _app.Watch.CheckNowAsync(CancellationToken.None);

        Assert.Equal(ServerStatus.On, _app.Watch.Status);
        await AssertStillAtTheOldPlaceAsync();
    }

    [Fact]
    public async Task PlainServerWithAKey_IsStillFoundTheOldWay()
    {
        using var app = await FinderTestApp.StartAsync();
        app.HomeServerIsOff();
        app.AddComputer();
        app.Discovery.Announcements.Add(PretendAnnouncement.At("192.168.1.33"));

        await app.SearchAsync();

        Assert.Equal("http://192.168.1.33:5080/", app.Saved.Address.AbsoluteUri);
    }
}
