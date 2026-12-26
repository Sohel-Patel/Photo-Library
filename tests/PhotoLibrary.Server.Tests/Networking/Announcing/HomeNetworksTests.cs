using System.Net;
using PhotoLibrary.Server.Networking.Announcing;

namespace PhotoLibrary.Server.Tests.Networking.Announcing;

/// <summary>On which networks of the computer the server may announce itself (task 4.9c, rule S4).</summary>
public sealed class HomeNetworksTests
{
    private static AdapterFacts Adapter(
        NetworkCategory category = NetworkCategory.Private, string address = "192.168.1.5", int prefix = 24,
        bool up = true, bool loopbackOrTunnel = false, bool gateway = true) =>
        new(11, up, loopbackOrTunnel, gateway, category, [(IPAddress.Parse(address), prefix)]);

    [Fact]
    public void PrivateNetwork_IsChosen_WithTheServersAddress()
    {
        var network = Assert.Single(HomeNetworks.Choose([Adapter()]));

        Assert.Equal(new HomeNetwork(11, IPAddress.Parse("192.168.1.5"), 24), network);
    }

    [Theory]
    [InlineData(NetworkCategory.Public)]
    [InlineData(NetworkCategory.Domain)]
    public void PublicNetwork_IsNotAnnounced(NetworkCategory category)
    {
        Assert.Empty(HomeNetworks.Choose([Adapter(category)]));
    }

    [Fact]
    public void UnknownNetwork_IsNotAnnounced()
    {
        Assert.Empty(HomeNetworks.Choose([Adapter(NetworkCategory.Unknown)]));
    }

    [Fact]
    public void AdapterThatIsOff_OrATunnel_OrWithoutARouter_IsNotAnnounced()
    {
        Assert.Empty(HomeNetworks.Choose([Adapter(up: false), Adapter(loopbackOrTunnel: true), Adapter(gateway: false)]));
    }

    [Theory]
    [InlineData("8.8.8.8")] // public
    [InlineData("127.0.0.1")]
    [InlineData("169.254.10.10")] // made up by Windows when the router gave none
    [InlineData("fe80::1")]
    public void AddressThatIsNotAHomeAddress_IsNotAnnounced(string address)
    {
        Assert.Empty(HomeNetworks.Choose([Adapter(address: address)]));
    }

    [Theory]
    [InlineData("192.168.1.77", 24, true)]
    [InlineData("192.168.2.77", 24, false)]
    [InlineData("192.168.2.77", 22, true)]
    [InlineData("192.168.1.9", 29, false)]
    [InlineData("10.0.0.1", 24, false)]
    [InlineData("::ffff:192.168.1.77", 24, true)] // the same IPv4 address, written the IPv6 way
    [InlineData("fe80::1", 24, false)]
    public void Subnet_IsReadFromTheMask(string other, int prefix, bool isNeighbour)
    {
        Assert.Equal(isNeighbour, new HomeNetwork(11, IPAddress.Parse("192.168.1.5"), prefix).Contains(IPAddress.Parse(other)));
    }
}
