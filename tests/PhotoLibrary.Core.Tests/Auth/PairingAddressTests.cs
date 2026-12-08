using PhotoLibrary.Core.Auth;

namespace PhotoLibrary.Core.Tests.Auth;

/// <summary>The form of an address in a pairing QR code (task 3.5a).</summary>
public class PairingAddressTests
{
    [Theory]
    [InlineData("http://192.168.1.20:5080", "http://192.168.1.20:5080")]
    [InlineData("http://192.168.1.20:5080/", "http://192.168.1.20:5080")] // the closing slash goes
    [InlineData("HTTP://MyPC.Local:5080", "http://mypc.local:5080")] // lower case
    [InlineData("  https://photos.example.com  ", "https://photos.example.com")] // spaces go
    [InlineData("https://photos.example.com:443", "https://photos.example.com")] // the default port goes
    [InlineData("http://[fd00::1]:5080", "http://[fd00::1]:5080")]
    [InlineData("http://127.0.0.1:41000", "http://127.0.0.1:41000")] // loopback is a form question only; the picker decides
    public void PlainServerAddresses_AreCleaned(string text, string expected)
    {
        Assert.True(PairingAddress.TryNormalize(text, out var address));
        Assert.Equal(expected, address);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("192.168.1.20:5080")] // no scheme
    [InlineData("ftp://192.168.1.20")]
    [InlineData("file:///C:/photos")]
    [InlineData("http://user:secret@192.168.1.20:5080")] // a user name in an address
    [InlineData("http://user@192.168.1.20:5080")]
    [InlineData("http://192.168.1.20:5080/pair")] // a path
    [InlineData("http://192.168.1.20:5080/?a=1")] // a query
    [InlineData("http://192.168.1.20:5080/#x")] // a fragment
    [InlineData("not an address")]
    public void NotPlainServerAddresses_AreRefused(string? text)
    {
        Assert.False(PairingAddress.TryNormalize(text, out var address));
        Assert.Equal("", address);
    }
}
