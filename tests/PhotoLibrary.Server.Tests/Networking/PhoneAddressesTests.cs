using System.Net;
using PhotoLibrary.Server.Networking;

namespace PhotoLibrary.Server.Tests.Networking;

/// <summary>Which addresses the startup log tells the person to open on the phone.</summary>
public sealed class PhoneAddressesTests
{
    private static NetworkAdapterInfo Adapter(
        string name, string address, bool isUp = true, bool loopbackOrTunnel = false, bool gateway = true) =>
        new(name, isUp, loopbackOrTunnel, gateway, [IPAddress.Parse(address)]);

    [Fact]
    public void WiFiAddress_IsShownAsPhoneLink()
    {
        var links = PhoneAddresses.Find([Adapter("Wi-Fi", "192.168.1.20")], port: 5080);

        Assert.Equal(["http://192.168.1.20:5080"], links);
    }

    [Fact]
    public void AdapterWithoutGateway_IsSkipped()
    {
        // Hyper-V, WSL and VirtualBox adapters have an address but no router: a phone cannot reach them.
        var links = PhoneAddresses.Find(
            [Adapter("Wi-Fi", "192.168.1.20"), Adapter("vEthernet (WSL)", "172.28.0.1", gateway: false)], port: 5080);

        Assert.Equal(["http://192.168.1.20:5080"], links);
    }

    [Fact]
    public void AdapterThatIsDown_IsSkipped()
    {
        var links = PhoneAddresses.Find([Adapter("Ethernet", "192.168.1.30", isUp: false)], port: 5080);

        Assert.Empty(links);
    }

    [Fact]
    public void LoopbackAndLinkLocal_AreSkipped()
    {
        var links = PhoneAddresses.Find(
            [Adapter("Loopback", "127.0.0.1", loopbackOrTunnel: true), Adapter("Wi-Fi", "169.254.10.20"), Adapter("Tunnel", "10.8.0.2", loopbackOrTunnel: true)],
            port: 5080);

        Assert.Empty(links);
    }

    [Fact]
    public void IPv6Only_IsSkipped()
    {
        var links = PhoneAddresses.Find([Adapter("Wi-Fi", "fe80::1234:5678:9abc:def0")], port: 5080);

        Assert.Empty(links);
    }

    [Fact]
    public void AdapterWithIPv6AndIPv4_ShowsOnlyTheIPv4()
    {
        var both = new NetworkAdapterInfo("Wi-Fi", true, false, true, [IPAddress.Parse("fe80::1"), IPAddress.Parse("192.168.1.20")]);

        Assert.Equal(["http://192.168.1.20:5080"], PhoneAddresses.Find([both], port: 5080));
    }

    [Fact]
    public void TwoNetworks_GiveTwoLinks()
    {
        var links = PhoneAddresses.Find([Adapter("Wi-Fi", "192.168.1.20"), Adapter("Ethernet", "192.168.1.21")], port: 5080);

        Assert.Equal(["http://192.168.1.20:5080", "http://192.168.1.21:5080"], links);
    }

    [Fact]
    public void NoNetwork_GivesNoLinks()
    {
        Assert.Empty(PhoneAddresses.Find([], port: 5080));
    }

    [Fact]
    public void LogLines_TellThePersonWhatToOpenOnThePhone()
    {
        var lines = PhoneAddresses.DescribeForLog([Adapter("Wi-Fi", "192.168.1.20")], port: 5080, listenOnNetwork: true);

        Assert.Equal(["Open http://192.168.1.20:5080 on your phone (same Wi-Fi as this computer)"], lines);
    }

    [Fact]
    public void LogLines_WithoutNetwork_SayThisComputerOnly()
    {
        var lines = PhoneAddresses.DescribeForLog([], port: 5080, listenOnNetwork: true);

        Assert.Contains("No home network found", Assert.Single(lines));
    }

    [Fact]
    public void LogLines_WhenListenOnNetworkIsFalse_SayThisComputerOnly_AndShowNoPhoneAddress()
    {
        var lines = PhoneAddresses.DescribeForLog([Adapter("Wi-Fi", "192.168.1.20")], port: 5080, listenOnNetwork: false);

        var line = Assert.Single(lines);
        Assert.Contains("ListenOnNetwork is false", line);
        Assert.DoesNotContain("192.168.1.20", line);
    }

    [Fact]
    public void RealAdapters_CanBeRead_WithoutAnError()
    {
        // The real computer: only checks that reading works (what it finds depends on the computer).
        var adapters = PhoneAddresses.ReadAdapters();

        Assert.NotNull(adapters);
    }
}
