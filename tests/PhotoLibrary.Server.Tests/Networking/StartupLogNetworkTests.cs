using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Networking;

/// <summary>The server's startup log says where to open it on the phone (a fake network is used, so the result is the same on every computer).</summary>
public sealed class StartupLogNetworkTests
{
    private static Action<IServiceCollection> FakeNetwork(params NetworkAdapterInfo[] adapters) =>
        services => services.AddSingleton<Func<IReadOnlyList<NetworkAdapterInfo>>>(() => adapters);

    private static readonly NetworkAdapterInfo WiFi = new("Wi-Fi", true, false, true, [IPAddress.Parse("192.168.1.20")]);

    [Fact]
    public async Task StartupLog_ShowsPhoneAddress()
    {
        await using var server = new ApiTestServer(configureServices: FakeNetwork(WiFi));

        var log = await server.ReadLogAsync();

        Assert.Contains("Open http://192.168.1.20:5080 on your phone", log);
    }

    [Fact]
    public async Task StartupLog_WithoutNetwork_SaysNoHomeNetworkFound()
    {
        await using var server = new ApiTestServer(configureServices: FakeNetwork());

        var log = await server.ReadLogAsync();

        Assert.Contains("No home network found", log);
        Assert.DoesNotContain("on your phone", log);
    }

    [Fact]
    public async Task StartupLog_SaysThisComputerOnly_WhenListenOnNetworkIsFalse()
    {
        await using var server = new ApiTestServer(
            extraSettings: new Dictionary<string, string?> { ["ListenOnNetwork"] = "false" },
            configureServices: FakeNetwork(WiFi));

        var log = await server.ReadLogAsync();

        Assert.Contains("ListenOnNetwork is false", log);
        Assert.DoesNotContain("192.168.1.20", log);
    }
}
