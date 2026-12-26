using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PhotoLibrary.Server.Networking.Announcing;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Library;
using PhotoLibrary.Server.Tests.Setup;
using PhotoLibrary.Server.Tests.WindowsService;

namespace PhotoLibrary.Server.Tests.Networking.Announcing;

/// <summary>The announcement inside a whole server (task 4.9c), on a pretend home network.</summary>
public sealed class ServerAnnouncementServiceTests
{
    private const string ServiceName = "ServerAnnouncementService";

    private static ApiTestServer Start(PretendHomeNetwork network, bool announce = true, bool listen = true) => new(
        extraSettings: new Dictionary<string, string?>
        {
            ["AnnounceOnNetwork"] = announce ? "true" : "false",
            ["ListenOnNetwork"] = listen ? "true" : "false",
            ["Port"] = "5091",
        },
        configureServices: services =>
        {
            services.AddSingleton<Func<IReadOnlyList<HomeNetwork>>>(() => network.Networks);
            services.AddSingleton<IMdnsLinkFactory>(network);
        });

    /// <summary>Lets the server's time go on, one look (5 s) at a time, until something is true (or it was given enough time).</summary>
    private static async Task<bool> LetTimePassUntilAsync(ApiTestServer server, Func<bool> isTrue, int looks = 200)
    {
        for (var i = 0; i < looks && !isTrue(); i++)
        {
            server.Clock.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(25);
        }

        return isTrue();
    }

    private static bool HasAnnouncer(IServiceProvider services) =>
        services.GetServices<IHostedService>().Any(service => service.GetType().Name == ServiceName);

    [Fact]
    public async Task AfterTheSetup_TheServerIsAnnounced_WithItsRealIdAndPort_AndNotBefore()
    {
        var network = new PretendHomeNetwork();
        await using var server = Start(network);
        await LetTimePassUntilAsync(server, () => network.Sent.Count > 0, looks: 10);
        Assert.Empty(network.Sent); // no account yet: nobody could connect

        await server.SetupAsync();
        Assert.True(await LetTimePassUntilAsync(server, () => network.Sent.Count > 0));

        using var info = JsonDocument.Parse(await server.Client.GetStringAsync("/api/v1/server/info"));
        var id = Guid.Parse(info.RootElement.GetProperty("serverId").GetString()!);
        Assert.Equal(new ServerAnnouncement(id, 5091).Hello(PretendHomeNetwork.Home.Address), network.Sent[0].Bytes);
    }

    [Fact]
    public async Task ServerName_PcName_AndVersion_AreNeverAnnounced()
    {
        var network = new PretendHomeNetwork();
        await using var server = Start(network);
        await server.SetupAsync(userName: "grandma", serverName: "Miller family photos");
        Assert.True(await LetTimePassUntilAsync(server, () => network.OpenLinks.Count > 0 && network.Sent.Count > 0));
        await network.OpenLinks[0].ReceiveAsync(PretendHomeNetwork.WhoIsThere(), PretendHomeNetwork.Phone);
        await network.OpenLinks[0].ReceiveAsync(PretendHomeNetwork.WhoIsThere(id: 7), new IPEndPoint(PretendHomeNetwork.Phone.Address, 50000));

        using var info = JsonDocument.Parse(await server.Client.GetStringAsync("/api/v1/server/info"));
        var version = info.RootElement.GetProperty("version").GetString()!;
        Assert.True(network.Sent.Count >= 3);
        Assert.All(network.Sent, packet =>
        {
            var text = Encoding.Latin1.GetString(packet.Bytes);
            foreach (var secret in new[] { Environment.MachineName, "Miller", "family", "grandma", version })
            {
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            }
        });
    }

    [Fact]
    public async Task ServerStop_SaysGoodbye()
    {
        var network = new PretendHomeNetwork();
        var server = Start(network);
        await server.SetupAsync();
        Assert.True(await LetTimePassUntilAsync(server, () => network.OpenLinks.Count > 0 && network.Sent.Count > 0));

        await server.DisposeAsync(); // a normal stop, like "sc stop"

        Assert.True(network.Sent[^1].IsGoodbye);
        Assert.Empty(network.OpenLinks);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ListenOnNetworkFalse_OrAnnounceOnNetworkFalse_AnnouncesNothing(bool announce, bool listen)
    {
        var network = new PretendHomeNetwork();
        await using var server = Start(network, announce, listen);
        await server.SetupAsync();

        Assert.False(await LetTimePassUntilAsync(server, () => network.Sent.Count > 0, looks: 20));
    }

    [Fact]
    public async Task FailedAnnouncement_DoesNotStopTheServer()
    {
        var network = new PretendHomeNetwork { OpeningFails = true };
        await using var server = Start(network);
        await server.SetupAsync();
        await LetTimePassUntilAsync(server, () => false, looks: 20);

        using var answer = await server.Client.GetAsync("/api/v1/server/info");
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var log = await server.ReadLogAsync();
        Assert.Equal(2, log.Split("The server cannot announce itself").Length); // one line, not one every 5 seconds

        network.OpeningFails = false;
        Assert.True(await LetTimePassUntilAsync(server, () => network.Sent.Count > 0)); // and it tried again by itself
    }

    [Fact]
    public async Task SetupMode_AnnouncesNothing()
    {
        await using var server = new SetupModeServer();

        Assert.False(HasAnnouncer(server.Factory.Services));
    }

    [Fact]
    public async Task LibraryNotFound_AnnouncesNothing()
    {
        await using var server = new LibraryTestServer(libraryId: new string('a', 32));
        server.Start(); // the folder of the library is not there

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await server.Client.GetAsync("/api/v1/server/info")).StatusCode);
        Assert.False(HasAnnouncer(server.Factory!.Services));
    }

    [Fact]
    public async Task NormalMode_HasTheAnnouncer()
    {
        // Without this one, the two tests above would also pass if somebody renamed the service.
        await using var server = new ApiTestServer();

        Assert.True(HasAnnouncer(server.Factory.Services));
    }

    [Fact]
    public void DevServer_DoesNotAnnounce_ButAnInstalledOneDoes()
    {
        static bool Setting(string file)
        {
            using var json = JsonDocument.Parse(
                RepoFiles.Read("src", "PhotoLibrary.Server", file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return json.RootElement.GetProperty("AnnounceOnNetwork").GetBoolean();
        }

        Assert.True(Setting("appsettings.json"));
        Assert.False(Setting("appsettings.Development.json"));
    }
}
