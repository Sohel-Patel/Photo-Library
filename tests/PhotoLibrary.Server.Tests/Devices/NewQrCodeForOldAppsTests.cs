using System.Security.Cryptography;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Server.Devices;
using OldReader = PhotoLibrary.Server.Tests.Devices.ReaderOf050.PairingLink;

namespace PhotoLibrary.Server.Tests.Devices;

/// <summary>Task 5.4e: the QR code with the server's key, read by a frozen copy of the reader in the apps 0.4.1 and 0.5.0 (folder ReaderOf050).</summary>
public sealed class NewQrCodeForOldAppsTests
{
    private const string Code = "AbCdEfGhIjKlMnOpQrSt-_";
    private static readonly Guid ServerId = Guid.Parse("0123456789abcdef0123456789abcdef");

    private static readonly string[] FourAddresses =
        ["http://192.168.100.200:50800", "http://192.168.101.201:50800", "https://photos.example-family-server.net", "http://10.20.30.40:50800"];

    private static string NewKeyAddress()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return ServerKeyInLink.BuildAddress(key.ExportSubjectPublicKeyInfo(), 65535);
    }

    [Theory]
    [InlineData("pair", 1)]
    [InlineData("pair", 4)]
    [InlineData("invite", 1)]
    [InlineData("invite", 4)]
    public void NewQrCode_IsReadByTheOldApps(string path, int addresses)
    {
        for (var i = 0; i < 50; i++) // other keys, other letters
        {
            var link = PairingLinkBuilder.Build(FourAddresses[..addresses], ServerId, Code, path, NewKeyAddress());

            var read = OldReader.ParseCore(link, "/" + path);

            Assert.NotNull(read);
            Assert.Equal(ServerId, read.ServerId);
            Assert.Equal(Code, read.Code);
            Assert.Equal(new Uri(FourAddresses[0]), read.Addresses[0]);
            Assert.EndsWith(".photolibrary.invalid", read.Addresses[^1].Host); // for an old app the last place to look, and nobody is there
        }
    }

    [Fact]
    public void NewQrCode_IsAtMost512Characters_WithFourAddresses()
    {
        var link = PairingLinkBuilder.Build(FourAddresses, ServerId, Code, "invite", NewKeyAddress());

        Assert.InRange(link.Length, 1, 512);
        Assert.Contains("k-", link);
        Assert.Equal(3, link.Split("&also=").Length - 1); // two more addresses and the key
    }

    [Fact]
    public void LongNames_TheKeyStays_AndAnAddressGoes()
    {
        var name = "https://" + string.Join('.', Enumerable.Repeat(new string('a', 40), 4)) + ".example";
        var key = NewKeyAddress();

        var link = PairingLinkBuilder.Build(["http://192.168.1.20:5080", name, name + "x"], ServerId, Code, "pair", key);

        Assert.InRange(link.Length, 1, 512);
        Assert.EndsWith(Uri.EscapeDataString(key), link);
        Assert.NotNull(OldReader.ParseCore(link, "/pair"));
    }

    [Fact]
    public void WithoutHttps_TheQrCodeIsTheSameAsBefore() =>
        Assert.Equal(
            $"http://192.168.1.20:5080/pair#v=1&id={ServerId:N}&code={Code}&also=http%3A%2F%2F10.0.0.5%3A5080",
            PairingLinkBuilder.Build(["http://192.168.1.20:5080", "http://10.0.0.5:5080"], ServerId, Code));
}
