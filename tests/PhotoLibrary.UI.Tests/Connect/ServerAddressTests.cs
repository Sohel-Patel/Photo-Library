using System.Text.Json;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>What the person types on the "Connect to your server" screen becomes a clean address.</summary>
public sealed class ServerAddressTests
{
    [Fact]
    public void AddressWithoutHttpAndPort_GetsHttpAndPort5080()
    {
        var result = ServerAddress.Parse("192.168.1.20");

        Assert.Equal("http://192.168.1.20:5080/", result.Address?.AbsoluteUri);
    }

    [Fact]
    public void AddressWithPort_KeepsThePort()
    {
        var result = ServerAddress.Parse("192.168.1.20:5090");

        Assert.Equal("http://192.168.1.20:5090/", result.Address?.AbsoluteUri);
    }

    [Fact]
    public void PortTypedAs80_IsNotReplacedByTheDefaultPort()
    {
        // Only the text shows that 80 was typed: a Uri says 80 for "http://host" as well.
        var result = ServerAddress.Parse("http://192.168.1.20:80");

        Assert.Equal(80, result.Address?.Port);
    }

    [Fact]
    public void HttpsAddressWithoutPort_UsesPort443()
    {
        var result = ServerAddress.Parse("https://photos.example.com");

        Assert.Equal("https://photos.example.com/", result.Address?.AbsoluteUri);
        Assert.Equal(443, result.Address?.Port);
    }

    [Fact]
    public void TypedHttpsAddressOfTheHomeNetwork_WithoutPort_UsesTheServersEncryptedPort()
    {
        Assert.Equal("https://192.168.1.20:5443/", ServerAddress.Parse("https://192.168.1.20").Address?.AbsoluteUri);
        Assert.Equal("https://192.168.1.20/", ServerAddress.Parse("https://192.168.1.20:443").Address?.AbsoluteUri); // typed: kept
        Assert.Equal("https://192.168.1.20/", ServerAddress.ParseFromCode("https://192.168.1.20").Address?.AbsoluteUri); // a QR code means what it says
    }

    [Fact]
    public void PastedLinkWithAPath_KeepsOnlyTheServerPart()
    {
        var result = ServerAddress.Parse("http://192.168.1.20:5080/login?returnUrl=%2F#top");

        Assert.Equal("http://192.168.1.20:5080/", result.Address?.AbsoluteUri);
    }

    [Fact]
    public void Ipv6AddressInBrackets_IsAccepted()
    {
        var withPort = ServerAddress.Parse("[fd7a::1]:5090");
        var withoutPort = ServerAddress.Parse("[fd7a::1]");

        Assert.Equal("http://[fd7a::1]:5090/", withPort.Address?.AbsoluteUri);
        Assert.Equal("http://[fd7a::1]:5080/", withoutPort.Address?.AbsoluteUri);
    }

    [Fact]
    public void NameAddress_IsAccepted_AndSpacesAndCapitalsAreCleanedUp()
    {
        var result = ServerAddress.Parse("  HTTP://Laptop.Local  ");

        Assert.Equal("http://laptop.local:5080/", result.Address?.AbsoluteUri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not an address!")]
    [InlineData("ftp://192.168.1.20")]
    [InlineData("user:pw@192.168.1.20")]
    [InlineData("http://user:pw@192.168.1.20:5080")]
    [InlineData("192.168.1.20:0")]
    [InlineData("192.168.1.20:99999")]
    [InlineData("http://")]
    [InlineData("://192.168.1.20")]
    public void BrokenAddresses_AreRefusedWithAnExample(string? typed)
    {
        var result = ServerAddress.Parse(typed);

        Assert.False(result.IsValid);
        Assert.Null(result.Address);
        Assert.Equal(ServerAddress.NotAnAddressMessage, result.Error);
        Assert.Contains("192.168.1.20:5080", result.Error); // the example
    }

    [Fact]
    public void DefaultPort_IsTheSameAsTheServersPort()
    {
        // The app cannot read the server's config, so it has its own copy of the number. If the server's default changes,
        // this test says so and the two cannot drift apart.
        var settings = Path.Combine(RepoRoot(), "src", "PhotoLibrary.Server", "appsettings.json");
        using var json = JsonDocument.Parse(File.ReadAllText(settings));

        Assert.Equal(ServerAddress.DefaultPort, json.RootElement.GetProperty("Port").GetInt32());
        Assert.Equal(ServerAddress.DefaultHttpsPort, json.RootElement.GetProperty("HttpsPort").GetInt32());
    }

    private static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("PhotoLibrary.slnx was not found above " + AppContext.BaseDirectory);
    }
}
