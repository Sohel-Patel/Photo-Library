using System.Net;
using PhotoLibrary.Contracts.Networking;

namespace PhotoLibrary.Server.Tests.Networking;

/// <summary>The shared "home network address" rule (task 3.5a: the server and the apps now use the same code).</summary>
public sealed class HomeAddressRulesTests
{
    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.1")]
    [InlineData("192.168.1.20")]
    [InlineData("169.254.1.1")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("::ffff:192.168.1.20")] // an IPv4 address written the IPv6 way
    public void HomeAddresses_AreHome(string text)
    {
        Assert.True(HomeAddressRules.IsHomeAddress(IPAddress.Parse(text)));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.15.0.1")]
    [InlineData("172.32.0.1")]
    [InlineData("100.64.1.1")] // CGNAT: the owner decided it is not home
    [InlineData("2001:4860:4860::8888")]
    [InlineData("::ffff:8.8.8.8")]
    public void InternetAddresses_AreNotHome(string text)
    {
        Assert.False(HomeAddressRules.IsHomeAddress(IPAddress.Parse(text)));
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.9.9.9", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("192.168.1.20", false)]
    [InlineData("8.8.8.8", false)]
    public void LoopbackAddresses_AreFound_AlsoWhenWrittenTheIPv6Way(string text, bool expected)
    {
        Assert.Equal(expected, HomeAddressRules.IsLoopbackAddress(IPAddress.Parse(text)));
    }
}
