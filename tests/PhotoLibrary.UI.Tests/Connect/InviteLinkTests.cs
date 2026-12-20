using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Reading the text of an invite QR code (task 4.6g). Same strict rules as a pairing code; only the path is <c>/invite</c>.</summary>
public sealed class InviteLinkTests
{
    private const string Id = "11111111111111111111111111111111";
    private const string Code = "AbCdEfGhIjKlMnOpQrStUv"; // 22 characters
    private const string Good = "http://192.168.1.20:5080/invite#v=1&id=" + Id + "&code=" + Code;

    [Fact]
    public void TheLinkTheServerBuilds_IsRead()
    {
        var result = InviteLink.Parse(Good);

        Assert.True(result.IsValid);
        Assert.Equal("http://192.168.1.20:5080/", Assert.Single(result.Link!.Addresses).AbsoluteUri);
        Assert.Equal(FakeServer.DefaultServerId, result.Link.ServerId);
        Assert.Equal(Code, result.Link.Code);
    }

    [Fact]
    public void APairingLink_IsNotAnInvite_AndAnInvite_IsNotAPairingLink()
    {
        Assert.False(InviteLink.Parse(Good.Replace("/invite#", "/pair#")).IsValid);
        Assert.False(PairingLink.Parse(Good).IsValid);
    }

    [Fact]
    public void TheFullAlsoAddresses_AreReadInOrder_AtMostThree()
    {
        var text = ConnectTestApp.InviteText("http://192.168.1.20:5080", null, Code, "http://192.168.56.1:5080", "https://photos.example.com");
        Assert.Equal(
            ["http://192.168.1.20:5080/", "http://192.168.56.1:5080/", "https://photos.example.com/"],
            InviteLink.Parse(text).Link!.Addresses.Select(a => a.AbsoluteUri).ToArray());

        var tooMany = ConnectTestApp.InviteText("http://192.168.1.20:5080", null, Code,
            "http://192.168.1.21:5080", "http://192.168.1.22:5080", "http://192.168.1.23:5080", "http://192.168.1.24:5080");
        Assert.False(InviteLink.Parse(tooMany).IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello world")]
    [InlineData("https://example.com/")]
    [InlineData("http://192.168.1.20:5080/invite")] // no part after the #
    [InlineData("http://192.168.1.20:5080/invite#v=2&id=11111111111111111111111111111111&code=AbCdEfGhIjKlMnOpQrStUv")] // wrong version
    [InlineData("http://192.168.1.20:5080/invite#v=1&id=1111&code=AbCdEfGhIjKlMnOpQrStUv")] // id too short
    [InlineData("http://192.168.1.20:5080/invite#v=1&id=11111111111111111111111111111111&code=short")] // code too short
    [InlineData("http://192.168.1.20:5080/invite#v=1&id=11111111111111111111111111111111&code=AbCdEfGhIjKlMnOpQrStUv&code=AbCdEfGhIjKlMnOpQrStUv")] // key twice
    [InlineData("http://192.168.1.20:5080/invite#v=1&id=11111111111111111111111111111111&code=AbCdEfGhIjKlMnOpQrStUv&x=1")] // unknown key
    [InlineData("http://user:pw@192.168.1.20:5080/invite#v=1&id=11111111111111111111111111111111&code=AbCdEfGhIjKlMnOpQrStUv")] // user info
    [InlineData("http://192.168.1.20:5080/invite?x=1#v=1&id=11111111111111111111111111111111&code=AbCdEfGhIjKlMnOpQrStUv")] // query
    [InlineData("ftp://192.168.1.20:5080/invite#v=1&id=11111111111111111111111111111111&code=AbCdEfGhIjKlMnOpQrStUv")] // not http
    public void ThingsThatAreNotAnInvite_AreRefused(string? text) => Assert.False(InviteLink.Parse(text).IsValid);

    [Fact]
    public void AVeryLongText_IsRefused() =>
        Assert.False(InviteLink.Parse(Good + "&also=" + new string('a', 600)).IsValid);

    [Fact]
    public void ToString_NeverShowsTheCode() => Assert.DoesNotContain(Code, InviteLink.Parse(Good).Link!.ToString(), StringComparison.Ordinal);
}
