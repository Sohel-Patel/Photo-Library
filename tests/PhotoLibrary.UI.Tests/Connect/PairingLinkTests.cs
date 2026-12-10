using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Reading the text of a pairing QR code. The text comes from a camera, so everything odd must be refused.</summary>
public sealed class PairingLinkTests
{
    private const string Id = "11111111111111111111111111111111";
    private const string Code = "AbCdEfGhIjKlMnOpQrStUv"; // 22 characters
    private const string Good = "http://192.168.1.20:5080/pair#v=1&id=" + Id + "&code=" + Code;

    [Fact]
    public void TheLinkTheServerBuilds_IsRead()
    {
        var result = PairingLink.Parse(Good);

        Assert.True(result.IsValid);
        Assert.Equal("http://192.168.1.20:5080/", Assert.Single(result.Link!.Addresses).AbsoluteUri);
        Assert.Equal(FakeServer.DefaultServerId, result.Link.ServerId);
        Assert.Equal(Code, result.Link.Code);
    }

    [Fact]
    public void TheFullAlsoAddresses_AreReadInOrder()
    {
        var text = ConnectTestApp.QrText(
            "http://192.168.1.20:5080", null, Code, "http://192.168.56.1:5080", "https://photos.example.com", "http://10.0.0.5:5080");

        var addresses = PairingLink.Parse(text).Link!.Addresses.Select(a => a.AbsoluteUri).ToArray();

        Assert.Equal(
            ["http://192.168.1.20:5080/", "http://192.168.56.1:5080/", "https://photos.example.com/", "http://10.0.0.5:5080/"],
            addresses);
    }

    [Fact]
    public void AnAddressThatIsThereTwice_IsKeptOnce()
    {
        var text = ConnectTestApp.QrText("http://192.168.1.20:5080", null, Code, "http://192.168.1.20:5080", "http://192.168.1.21:5080");

        Assert.Equal(2, PairingLink.Parse(text).Link!.Addresses.Count);
    }

    [Fact]
    public void MoreThanThreeAlsoAddresses_AreRefused()
    {
        var text = ConnectTestApp.QrText("http://192.168.1.20:5080", null, Code,
            "http://192.168.1.21:5080", "http://192.168.1.22:5080", "http://192.168.1.23:5080", "http://192.168.1.24:5080");

        Assert.False(PairingLink.Parse(text).IsValid);
    }

    [Fact]
    public void AnAddressWithoutAPort_GetsTheDefaultPortLikeATypedAddress()
    {
        var result = PairingLink.Parse("http://192.168.1.20/pair#v=1&id=" + Id + "&code=" + Code);

        Assert.Equal("http://192.168.1.20:5080/", result.Link!.Addresses[0].AbsoluteUri);
    }

    [Fact]
    public void AnHttpsAddress_KeepsItsScheme()
    {
        var result = PairingLink.Parse("https://photos.example.com/pair#v=1&id=" + Id + "&code=" + Code);

        Assert.Equal("https://photos.example.com/", result.Link!.Addresses[0].AbsoluteUri);
    }

    [Fact]
    public void SpacesAndLineBreaksAroundTheText_AreIgnored()
    {
        Assert.True(PairingLink.Parse("  " + Good + "\r\n").IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("hello")]
    [InlineData("https://www.example.com/")]
    [InlineData("https://www.example.com/pair")] // no fragment
    [InlineData("WIFI:S:home;T:WPA;P:secret;;")] // another kind of QR code
    [InlineData("ftp://192.168.1.20:5080/pair#v=1&id=" + Id + "&code=" + Code)]
    [InlineData("http://192.168.1.20:5080/pairs#v=1&id=" + Id + "&code=" + Code)]
    [InlineData("http://192.168.1.20:5080/x/pair#v=1&id=" + Id + "&code=" + Code)]
    [InlineData("http://192.168.1.20:5080//pair#v=1&id=" + Id + "&code=" + Code)]
    [InlineData("http://192.168.1.20:5080/pair?a=1#v=1&id=" + Id + "&code=" + Code)]
    [InlineData("http://user:pass@192.168.1.20:5080/pair#v=1&id=" + Id + "&code=" + Code)]
    [InlineData("http://192.168.1.20:5080/Pair#v=1&id=" + Id + "&code=" + Code)]
    public void NotAPairingLink_IsRefused(string? text)
    {
        var result = PairingLink.Parse(text);

        Assert.False(result.IsValid);
        Assert.Equal(PairingTexts.NotAPairingCode, result.Error);
    }

    [Theory]
    [InlineData("v=2&id=" + Id + "&code=" + Code)] // a newer version we do not know
    [InlineData("id=" + Id + "&code=" + Code)] // no version
    [InlineData("v=1&code=" + Code)] // no id
    [InlineData("v=1&id=" + Id)] // no code
    [InlineData("v=1&id=1111111111111111111111111111111&code=" + Code)] // id one character short
    [InlineData("v=1&id=1111111111111111111111111111111g&code=" + Code)] // not hex
    [InlineData("v=1&id=11111111-1111-1111-1111-111111111111&code=" + Code)] // the wrong way to write an id
    [InlineData("v=1&id=" + Id + "&code=AbCdEfGhIjKlMnOpQrStU")] // 21 characters
    [InlineData("v=1&id=" + Id + "&code=AbCdEfGhIjKlMnOpQrStUvW")] // 23 characters
    [InlineData("v=1&id=" + Id + "&code=AbCdEfGhIjKlMnOpQrSt+/")] // not base64url
    [InlineData("v=1&id=" + Id + "&code=" + Code + "&code=" + Code)] // a key twice
    [InlineData("v=1&v=1&id=" + Id + "&code=" + Code)]
    [InlineData("v=1&id=" + Id + "&code=" + Code + "&extra=1")] // an unknown key
    [InlineData("v=1&id=" + Id + "&code=" + Code + "&")] // an empty part
    [InlineData("v=1&id=" + Id + "&code=")] // an empty value
    [InlineData("v=1&id=" + Id + "&code=" + Code + "&also=192.168.1.21:5080")] // not a full address
    [InlineData("v=1&id=" + Id + "&code=" + Code + "&also=http%3A%2F%2F192.168.1.21%3A5080%2Fpair")] // an address with a path
    [InlineData("v=1&id=" + Id + "&code=" + Code + "&also=http%3A%2F%2Fadmin%3Apw%40192.168.1.21%3A5080")] // a user name in it
    [InlineData("v=1&id=" + Id + "&code=" + Code + "&also=ftp%3A%2F%2F192.168.1.21")] // another scheme
    [InlineData("v=1&id=" + Id + "&code=" + Code + "&also=%ZZ")] // broken percent coding
    public void ABadFragment_IsRefused(string fragment)
    {
        Assert.False(PairingLink.Parse("http://192.168.1.20:5080/pair#" + fragment).IsValid);
    }

    [Fact]
    public void TextWithASpaceInside_IsRefused()
    {
        Assert.False(PairingLink.Parse("http://192.168.1.20:5080/pair#v=1&id=" + Id + "&code=" + Code + " &also=x").IsValid);
    }

    [Fact]
    public void TextWithLettersOutsideAscii_IsRefused()
    {
        Assert.False(PairingLink.Parse("http://192.168.1.20:5080/pair#v=1&id=" + Id + "&code=AbCdEfGhIjKlMnOpQrStéé").IsValid);
    }

    [Fact]
    public void TextOver512Characters_IsRefused()
    {
        var text = Good + "&also=" + new string('a', 600);

        Assert.False(PairingLink.Parse(text).IsValid);
    }

    [Fact]
    public void PrintingALink_NeverShowsTheCode()
    {
        var link = PairingLink.Parse(Good).Link!;

        Assert.DoesNotContain(Code, link.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Code, PairingLink.Parse(Good).ToString(), StringComparison.Ordinal);
    }
}
