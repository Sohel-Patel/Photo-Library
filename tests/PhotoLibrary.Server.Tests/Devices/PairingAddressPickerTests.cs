using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server.Devices;
using PhotoLibrary.Server.Networking;

namespace PhotoLibrary.Server.Tests.Devices;

/// <summary>Which addresses go into a pairing QR code (decision Q4 of task 3.5).</summary>
public sealed class PairingAddressPickerTests
{
    private static readonly Dictionary<string, IPAddress[]> Names = new()
    {
        ["photos.example.com"] = [IPAddress.Parse("93.184.216.34")], // a public name
        ["mypc.local"] = [IPAddress.Parse("192.168.1.50")], // a home name
        ["sneaky.example.com"] = [IPAddress.Parse("127.0.0.1")], // a name that points to this computer
        ["mixed.example.com"] = [IPAddress.Parse("192.168.1.50"), IPAddress.Parse("93.184.216.34")], // one address is outside the home
    };

    private sealed class FakeResolver : IHostNameResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(Names.TryGetValue(host, out var found) ? found : []);
    }

    private static PairingAddressPicker NewPicker(
        bool listenOnNetwork = true, string[]? pairingAddresses = null, params NetworkAdapterInfo[] adapters)
    {
        var options = Options.Create(new PhotoLibraryOptions
        {
            Port = 5080,
            ListenOnNetwork = listenOnNetwork,
            PairingAddresses = pairingAddresses ?? [],
        });
        var network = adapters.Length > 0 ? adapters : [PairingTestKit.WiFi];
        return new PairingAddressPicker(options, new PhoneAddressService(options, () => network), new FakeResolver());
    }

    private static Task<PairingAddressChoice> PickAsync(PairingAddressPicker picker, string scheme, string host) =>
        picker.PickAsync(scheme, new HostString(host), CancellationToken.None);

    [Fact]
    public async Task AHomeHttpAddress_GoesFirst_BeforeTheFoundOnes()
    {
        var choice = await PickAsync(NewPicker(), "http", "192.168.56.1:5080");

        Assert.Equal(["http://192.168.56.1:5080", "http://192.168.1.20:5080"], choice.Addresses);
    }

    [Fact]
    public async Task AnHttpsName_GoesFirst()
    {
        var choice = await PickAsync(NewPicker(), "https", "photos.example.com");

        Assert.Equal(["https://photos.example.com", "http://192.168.1.20:5080"], choice.Addresses);
    }

    [Fact]
    public async Task AHomeNameOverHttp_GoesFirst()
    {
        var choice = await PickAsync(NewPicker(), "http", "mypc.local:5080");

        Assert.Equal("http://mypc.local:5080", choice.Addresses[0]);
    }

    [Theory]
    [InlineData("http", "localhost:5080")]
    [InlineData("https", "localhost")]
    [InlineData("http", "LOCALHOST:5080")]
    [InlineData("http", "photos.localhost:5080")]
    [InlineData("http", "127.0.0.1:5080")]
    [InlineData("https", "127.0.0.1")]
    [InlineData("http", "127.5.5.5:5080")]
    [InlineData("http", "[::1]:5080")]
    [InlineData("https", "[::1]")]
    [InlineData("http", "[::ffff:127.0.0.1]:5080")]
    [InlineData("http", "0.0.0.0:5080")]
    [InlineData("http", "sneaky.example.com:5080")] // a name that points to this computer
    [InlineData("https", "sneaky.example.com")]
    public async Task ThisComputerOnly_IsNeverAdded(string scheme, string host)
    {
        var choice = await PickAsync(NewPicker(), scheme, host);

        Assert.Equal(["http://192.168.1.20:5080"], choice.Addresses); // only the found address is left
    }

    [Theory]
    [InlineData("http", "8.8.8.8:5080")] // plain http to the internet
    [InlineData("http", "photos.example.com")] // a public name over plain http
    [InlineData("http", "mixed.example.com:5080")] // one address behind the name is outside the home
    [InlineData("http", "unknown.example.com:5080")] // a name that cannot be found: nothing can be said about it
    [InlineData("http", "100.64.1.1:5080")] // CGNAT is not home
    public async Task PlainHttpOutsideTheHome_IsNeverAdded(string scheme, string host)
    {
        var choice = await PickAsync(NewPicker(), scheme, host);

        Assert.Equal(["http://192.168.1.20:5080"], choice.Addresses);
    }

    [Fact]
    public async Task AnHttpsNameThatCannotBeLookedUpHere_IsStillAdded()
    {
        // The phone may find it through a proxy or its own DNS. https is allowed to any name.
        var choice = await PickAsync(NewPicker(), "https", "unknown.example.com");

        Assert.Equal("https://unknown.example.com", choice.Addresses[0]);
    }

    [Theory]
    [InlineData("user@192.168.1.20:5080")] // a user name inside the address
    [InlineData("192.168.1.20:5080/x")]
    [InlineData("a b")]
    public async Task OddHostText_IsIgnored(string host)
    {
        var choice = await PickAsync(NewPicker(), "http", host);

        Assert.Equal(["http://192.168.1.20:5080"], choice.Addresses);
    }

    [Fact]
    public async Task TheSameAddressTwice_IsListedOnce()
    {
        var choice = await PickAsync(NewPicker(), "http", "192.168.1.20:5080"); // the page was opened at the found address

        Assert.Equal(["http://192.168.1.20:5080"], choice.Addresses);
    }

    [Fact]
    public async Task AtMostFourAddresses_AreGiven()
    {
        var adapters = Enumerable.Range(1, 6)
            .Select(n => new NetworkAdapterInfo($"net{n}", true, false, true, [IPAddress.Parse($"10.0.{n}.1")]))
            .ToArray();

        var choice = await PickAsync(NewPicker(adapters: adapters), "https", "photos.example.com");

        Assert.Equal(4, choice.Addresses.Count);
        Assert.Equal("https://photos.example.com", choice.Addresses[0]);
    }

    [Fact]
    public async Task ThePairingAddressesSetting_ReplacesTheFoundAddresses()
    {
        var picker = NewPicker(pairingAddresses: ["https://photos.example.com", "http://127.0.0.1:41000"]);

        var choice = await PickAsync(picker, "http", "localhost:5080");

        // The owner wrote it, so a loopback address is allowed here (the phone check reaches its server this way).
        Assert.Equal(["https://photos.example.com", "http://127.0.0.1:41000"], choice.Addresses);
    }

    [Fact]
    public async Task ThePageAddress_StillGoesBeforeThePairingAddressesSetting()
    {
        var picker = NewPicker(pairingAddresses: ["http://127.0.0.1:41000"]);

        var choice = await PickAsync(picker, "http", "192.168.56.1:5080");

        Assert.Equal(["http://192.168.56.1:5080", "http://127.0.0.1:41000"], choice.Addresses);
    }

    [Fact]
    public async Task NoHomeNetwork_AndLocalhost_GivesNoAddress_AndSaysWhy()
    {
        var picker = NewPicker(adapters: new NetworkAdapterInfo("Wi-Fi", false, false, true, [IPAddress.Parse("192.168.1.20")]));

        var choice = await PickAsync(picker, "http", "localhost:5080");

        Assert.Empty(choice.Addresses);
        Assert.Contains("no home network", choice.NoAddressReason);
    }

    [Fact]
    public async Task ListenOnNetworkOff_GivesNoAddress_AndSaysWhy()
    {
        var choice = await PickAsync(NewPicker(listenOnNetwork: false), "http", "localhost:5080");

        Assert.Empty(choice.Addresses);
        Assert.Contains("ListenOnNetwork", choice.NoAddressReason);
    }

    [Fact]
    public async Task ListenOnNetworkOff_StillAllowsAnHttpsAddress()
    {
        // For example a reverse proxy with its own https name in front of a server that listens on this computer only.
        var choice = await PickAsync(NewPicker(listenOnNetwork: false), "https", "photos.example.com");

        Assert.Equal(["https://photos.example.com"], choice.Addresses);
    }
}
