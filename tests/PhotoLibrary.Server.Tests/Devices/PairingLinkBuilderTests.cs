using PhotoLibrary.Server.Devices;

namespace PhotoLibrary.Server.Tests.Devices;

/// <summary>The text of the pairing QR code (task 3.5a).</summary>
public sealed class PairingLinkBuilderTests
{
    private static readonly Guid ServerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private const string Code = "AbCdEfGhIjKlMnOpQrStUv";

    [Fact]
    public void TheLink_IsAWebLink_WithTheSecretAfterTheHash()
    {
        var link = PairingLinkBuilder.Build(["http://192.168.1.20:5080"], ServerId, Code);

        Assert.Equal("http://192.168.1.20:5080/pair#v=1&id=0f8fad5bd9cb469fa16570867728950e&code=AbCdEfGhIjKlMnOpQrStUv", link);
        // A browser never sends the part after "#" to a server, so the code stays on the phone if the camera app opens the link.
        Assert.DoesNotContain(Code, link[..link.IndexOf('#')]);
    }

    [Fact]
    public void AnInviteLink_HasTheSameFormat_WithTheInvitePath()
    {
        var link = PairingLinkBuilder.Build(["http://192.168.1.20:5080"], ServerId, Code, "invite");

        Assert.Equal("http://192.168.1.20:5080/invite#v=1&id=0f8fad5bd9cb469fa16570867728950e&code=AbCdEfGhIjKlMnOpQrStUv", link);
    }

    [Fact]
    public void OtherAddresses_AreAddedAsAlso_PercentEncoded_AtMostThree()
    {
        var link = PairingLinkBuilder.Build(
            ["http://10.0.0.1:5080", "http://10.0.1.1:5080", "https://photos.example.com", "http://10.0.2.1:5080", "http://10.0.3.1:5080"],
            ServerId, Code);

        var also = link.Split('&').Where(part => part.StartsWith("also=", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, also.Count);
        Assert.Equal("also=http%3A%2F%2F10.0.1.1%3A5080", also[0]);
        Assert.Equal("also=https%3A%2F%2Fphotos.example.com", also[1]);
        Assert.DoesNotContain("10.0.3.1", link); // the fifth address does not fit
    }

    [Fact]
    public void TheLink_IsShortEnoughForASmallQrCode()
    {
        var link = PairingLinkBuilder.Build(["http://192.168.1.20:5080", "http://192.168.56.1:5080"], ServerId, Code);

        Assert.True(link.Length < 200, $"The link has {link.Length} characters.");
    }
}
