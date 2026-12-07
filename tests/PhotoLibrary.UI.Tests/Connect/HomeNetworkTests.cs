using System.Net;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>The rule "plain http only on the home network".</summary>
public sealed class HomeNetworkTests
{
    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("192.168.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("169.254.1.1")]
    [InlineData("127.0.0.1")]
    [InlineData("fe80::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("::1")]
    [InlineData("::ffff:192.168.1.20")]
    public void HomeAddresses_AreOnTheHomeNetwork(string address) =>
        Assert.True(HomeNetwork.IsHomeAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("192.169.0.1")]
    [InlineData("11.0.0.1")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("::ffff:8.8.8.8")]
    public void InternetAddresses_AreNotOnTheHomeNetwork(string address) =>
        Assert.False(HomeNetwork.IsHomeAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("100.64.0.1")]
    [InlineData("100.100.100.100")]
    [InlineData("100.127.255.254")]
    public void ProviderSharedRange_IsNotOnTheHomeNetwork(string address)
    {
        // 100.64.0.0/10: internet providers (for example Jio) use it for CGNAT. The owner decided: not home.
        Assert.False(HomeNetwork.IsHomeAddress(IPAddress.Parse(address)));
    }

    [Fact]
    public async Task HttpToAHomeAddress_IsAllowed_WithoutAskingTheNameLookup()
    {
        var resolver = new FakeResolver();

        var answer = await new HomeNetwork(resolver).CheckAsync(new Uri("http://192.168.1.20:5080/"), CancellationToken.None);

        Assert.Equal(HomeNetworkAnswer.Allowed, answer);
        Assert.Equal(0, resolver.Questions);
    }

    [Fact]
    public async Task HttpToAnInternetAddress_IsNotAllowed()
    {
        var answer = await new HomeNetwork(new FakeResolver()).CheckAsync(new Uri("http://8.8.8.8:5080/"), CancellationToken.None);

        Assert.Equal(HomeNetworkAnswer.NotHomeNetwork, answer);
    }

    [Fact]
    public async Task NameThatPointsOnlyToHomeAddresses_IsAllowedForHttp()
    {
        var resolver = new FakeResolver();
        resolver.Names["laptop.local"] = [IPAddress.Parse("192.168.1.20"), IPAddress.Parse("fe80::1")];

        var answer = await new HomeNetwork(resolver).CheckAsync(new Uri("http://laptop.local:5080/"), CancellationToken.None);

        Assert.Equal(HomeNetworkAnswer.Allowed, answer);
    }

    [Fact]
    public async Task NameWithOneInternetAddress_IsRefusedForHttp()
    {
        // The request could go to the internet address, so one is enough to refuse.
        var resolver = new FakeResolver();
        resolver.Names["sneaky.example.com"] = [IPAddress.Parse("192.168.1.20"), IPAddress.Parse("93.184.216.34")];

        var answer = await new HomeNetwork(resolver).CheckAsync(new Uri("http://sneaky.example.com:5080/"), CancellationToken.None);

        Assert.Equal(HomeNetworkAnswer.NotHomeNetwork, answer);
    }

    [Fact]
    public async Task NameThatIsNotKnown_CannotBeFound()
    {
        var answer = await new HomeNetwork(new FakeResolver()).CheckAsync(new Uri("http://no-such-pc:5080/"), CancellationToken.None);

        Assert.Equal(HomeNetworkAnswer.CannotFindName, answer);
    }

    [Theory]
    [InlineData("https://8.8.8.8/")]
    [InlineData("https://photos.example.com/")]
    public async Task HttpsToTheInternet_IsAllowed_WithoutAskingTheNameLookup(string address)
    {
        var resolver = new FakeResolver();

        var answer = await new HomeNetwork(resolver).CheckAsync(new Uri(address), CancellationToken.None);

        Assert.Equal(HomeNetworkAnswer.Allowed, answer);
        Assert.Equal(0, resolver.Questions);
    }
}
