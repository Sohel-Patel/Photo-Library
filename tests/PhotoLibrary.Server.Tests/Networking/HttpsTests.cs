using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Makaretu.Dns;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.Contracts.Networking;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Networking.Announcing;
using PhotoLibrary.UI.Connect;
using static PhotoLibrary.Server.Tests.Networking.Announcing.PretendHomeNetwork;

namespace PhotoLibrary.Server.Tests.Networking;

/// <summary>
/// Task 5.4b: the second port for encrypted connections. Most tests start a real server process on its own temp folder and free ports,
/// this computer only. The HTTP port must work exactly as before in every one of them.
/// </summary>
public sealed class HttpsTests : IAsyncLifetime
{
    private const string Admin = "https-admin";
    private const string Password = "Https-test-password-1";

    private readonly string _root = Directory.CreateTempSubdirectory("PhotoLibraryTests-").FullName;
    private readonly List<HttpsServer> _servers = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var server in _servers)
        {
            await server.DisposeAsync();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A file of a server that just ended is still held for a moment.
        }
    }

    private HttpsServer Server(string name = "one")
    {
        var server = HttpsServer.In(_root, name);
        _servers.Add(server);
        return server;
    }

    [Fact]
    public async Task Certificate_HasTheSavedServerKey_AndBothPortsAnswer()
    {
        var server = await Server().StartAsync();

        Assert.Equal(await server.SavedPublicKeyAsync(), await server.ShownPublicKeyAsync());
        Assert.Equal(server.HttpsPort, (await server.InfoAsync()).HttpsPort); // InfoAsync asks over plain HTTP, as before
    }

    [Fact]
    public async Task Certificate_StaysTheSame_AfterARestart()
    {
        var server = await Server().StartAsync();
        var first = await server.ShownPublicKeyAsync();
        await server.KillAsync();

        await server.StartAsync();

        Assert.Equal(first, await server.ShownPublicKeyAsync());
    }

    [Fact]
    public async Task TwoLibraries_KeepTheirOwnKeyAndCertificate_AlsoAfterOneIsKilled()
    {
        var one = await Server("one").StartAsync();
        var two = await Server("two").StartAsync();
        var keyOfOne = await one.SavedPublicKeyAsync();
        var keyOfTwo = await two.SavedPublicKeyAsync();
        Assert.NotEqual(keyOfOne, keyOfTwo);
        Assert.Equal(keyOfOne, await one.ShownPublicKeyAsync());
        Assert.Equal(keyOfTwo, await two.ShownPublicKeyAsync());

        await one.KillAsync();
        Assert.Equal(keyOfTwo, await two.ShownPublicKeyAsync()); // the other server does not notice

        await one.StartAsync();
        Assert.Equal(keyOfOne, await one.ShownPublicKeyAsync());
        Assert.Equal(keyOfTwo, await two.ShownPublicKeyAsync());
    }

    [Fact]
    public async Task SecondServerOnTheSameLibrary_RunsWithoutHttps_AndLeavesTheFirstAlone()
    {
        var first = await Server().StartAsync();
        var second = first.SecondOnTheSameFolder();
        _servers.Add(second);

        await second.StartAsync();

        Assert.Null((await second.InfoAsync()).HttpsPort);
        await second.KillAsync();
        Assert.Equal(await first.SavedPublicKeyAsync(), await first.ShownPublicKeyAsync());
    }

    [Fact]
    public async Task KilledServer_LeavesAtMostOneCopy()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var server = Server();
        for (var i = 0; i < 3; i++)
        {
            await server.StartAsync();
            await server.ShownPublicKeyAsync();
            await server.KillAsync();

            Assert.Equal(1, server.SavedWindowsKeys());
        }
    }

    [Fact]
    public async Task CleanStop_LeavesNoCopy()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var server = Server();
        Directory.CreateDirectory(server.Folder);
        await using (var app = ServerHost.Build(server.Arguments("--applicationName", "PhotoLibrary.Server")))
        {
            await app.StartAsync();
            await server.ShownPublicKeyAsync();
            Assert.Equal(1, server.SavedWindowsKeys());

            await app.StopAsync();
        }

        Assert.Equal(0, server.SavedWindowsKeys());
    }

    [Fact]
    public async Task HttpsPortTaken_TheServerStillStarts_WithoutHttps()
    {
        var server = Server();
        var other = new TcpListener(IPAddress.Loopback, server.HttpsPort);
        other.Start();
        try
        {
            await server.StartAsync();

            Assert.Null((await server.InfoAsync()).HttpsPort);
            Assert.Contains(await WarningsAsync(server), w => w.Contains($"port {server.HttpsPort} is used by another program", StringComparison.Ordinal));
        }
        finally
        {
            other.Stop();
        }
    }

    [Fact]
    public async Task DamagedKey_TheServerStillStarts_WithoutHttps()
    {
        var server = Server();
        Directory.CreateDirectory(Path.GetDirectoryName(server.KeyFile)!);
        await File.WriteAllTextAsync(server.KeyFile, "this is not a key");

        await server.StartAsync();

        Assert.Null((await server.InfoAsync()).HttpsPort);
        Assert.Contains(await WarningsAsync(server), w => w.Contains("key file cannot be used", StringComparison.Ordinal));
        Assert.Equal("this is not a key", await File.ReadAllTextAsync(server.KeyFile)); // never replaced
    }

    [Fact]
    public async Task SetupMode_HasNoHttps()
    {
        var server = Server();

        await server.StartAsync("--StorageRoot", ""); // the last one wins: no storage folder chosen yet

        Assert.Null((await server.InfoAsync()).HttpsPort);
        await Assert.ThrowsAsync<HttpRequestException>(() => server.ShownPublicKeyAsync());
    }

    [Fact]
    public async Task HttpsSwitchedOff_HasNoHttps_AndNoWarning()
    {
        var server = Server();

        await server.StartAsync("--HttpsPort", "0");

        Assert.Null((await server.InfoAsync()).HttpsPort);
        Assert.Empty(await WarningsAsync(server));
    }

    [Fact]
    public async Task CopiedLibrary_KeepsTheSameServerKey_AndCertificateKey()
    {
        var original = await Server("original").StartAsync();
        await SetUpAsync(original);
        var key = await original.ShownPublicKeyAsync();
        await original.KillAsync();
        var copy = Server("copy");
        CopyFolder(original.Library, copy.Library);

        await copy.StartAsync();

        Assert.Equal(key, await copy.ShownPublicKeyAsync());
        Assert.Empty(await WarningsAsync(copy));
    }

    [Fact]
    public async Task RestoredDatabaseCopy_KeepsTheSameServerKey()
    {
        var server = await Server().StartAsync();
        await SetUpAsync(server);
        var key = await server.ShownPublicKeyAsync();
        await server.KillAsync();
        await server.StartAsync(); // the start makes a database copy in backups/db
        await server.KillAsync();
        var copy = Directory.GetFiles(Path.Combine(server.Library, "backups", "db")).Order().Last();
        foreach (var file in Directory.GetFiles(Path.Combine(server.Library, "data"), "library.db*"))
        {
            File.Delete(file);
        }

        File.Copy(copy, Path.Combine(server.Library, "data", "library.db"));

        await server.StartAsync();

        Assert.Equal(key, await server.ShownPublicKeyAsync());
        Assert.Empty(await WarningsAsync(server));
    }

    [Fact]
    public async Task KeyFileMissingInAUsedLibrary_TheAdminIsTold_UntilTheOldFileIsBack()
    {
        var server = await Server().StartAsync();
        Assert.Empty(await WarningsAsync(server)); // sets the server up too
        await server.KillAsync();
        var old = await File.ReadAllTextAsync(server.KeyFile);
        File.Delete(server.KeyFile);

        await server.StartAsync();
        Assert.Contains(await WarningsAsync(server), w => w.StartsWith("This server has a new security key.", StringComparison.Ordinal));
        Assert.Contains("This server has a new security key", server.Log);
        await server.KillAsync();
        await server.StartAsync();
        Assert.NotEmpty(await WarningsAsync(server)); // still said at the next start
        await server.KillAsync();

        await File.WriteAllTextAsync(server.KeyFile, old);
        await server.StartAsync();
        Assert.Empty(await WarningsAsync(server));
    }

    [Fact]
    public async Task NewKeyWarning_StaysClosed_UntilTheKeyChangesAgain()
    {
        // Task 5.4g. The admin closes it once; a restart does not bring it back, another new key does.
        var server = await Server().StartAsync();
        await SetUpAsync(server);
        await ReplaceKeyAsync(server);
        Assert.NotEmpty(await WarningsAsync(server));

        using (var admin = await AdminClientAsync(server))
        {
            using var closed = await admin.PostAsync("api/v1/admin/new-key-warning/close", null);
            closed.EnsureSuccessStatusCode();
        }

        Assert.Empty(await WarningsAsync(server));
        await server.KillAsync();
        await server.StartAsync();
        Assert.Empty(await WarningsAsync(server));

        await ReplaceKeyAsync(server);
        Assert.NotEmpty(await WarningsAsync(server));
    }

    private static async Task ReplaceKeyAsync(HttpsServer server)
    {
        await server.KillAsync();
        File.Delete(server.KeyFile);
        await server.StartAsync();
    }

    [Fact]
    public async Task SwitchCanBeTurnedOn_OnTheServerPc_WhileHttpsRuns()
    {
        var server = await Server().StartAsync();
        await SetUpAsync(server);
        using var admin = await AdminClientAsync(server);

        using var on = await admin.PutAsJsonAsync("api/v1/admin/encryption", new { onlyEncrypted = true });
        on.EnsureSuccessStatusCode();
        await server.KillAsync();
        await server.StartAsync();

        // This computer: plain HTTP still works, and the choice survived the restart.
        var now = await admin.GetFromJsonAsync<PhotoLibrary.Contracts.Admin.EncryptionResponse>("api/v1/admin/encryption");
        Assert.True(now!.OnlyEncrypted);
        Assert.True(now.IsRunning);
    }

    [Fact]
    public async Task PrivateKey_IsNeverInTheLogOrAnAnswer()
    {
        var server = await Server().StartAsync();
        await SetUpAsync(server);
        var secret = (await File.ReadAllTextAsync(server.KeyFile)).Trim();
        using var http = await AdminClientAsync(server);
        var answers = new StringBuilder();
        foreach (var path in new[] { "api/v1/server/info", "api/v1/admin/overview" })
        {
            answers.Append(await http.GetStringAsync(path));
        }

        await server.ShownPublicKeyAsync();
        var everything = answers + server.Log;

        // The end of the text is the private number; the start is the same for every key of this kind.
        Assert.DoesNotContain(secret[40..80], everything);
    }

    [Fact]
    public async Task QrCodes_CarryTheKeyThatTheServerShows()
    {
        // Task 5.4e: a real server, both kinds of QR code. The key in them is the one a phone sees on the encrypted port.
        var server = await Server().StartAsync("--PairingAddresses:0", "http://192.168.1.20:5080");
        await SetUpAsync(server);
        var key = "&also=" + Uri.EscapeDataString(ServerKeyInLink.BuildAddress(await server.ShownPublicKeyAsync(), server.HttpsPort));
        using var admin = await AdminClientAsync(server);

        using var made = await admin.PostAsJsonAsync("api/v1/admin/invites", new { });
        var invite = (await made.Content.ReadFromJsonAsync<InviteCreatedResponse>())!;
        Assert.EndsWith(key, invite.InviteLink);

        using var http = new HttpClient { BaseAddress = admin.BaseAddress };
        using var accepted = await http.PostAsJsonAsync("api/v1/invites/accept", new InviteAcceptRequest
        {
            Code = InviteLink.Parse(invite.InviteLink).Link!.Code, UserName = "grandma", Password = Password, DeviceName = "Phone",
        });
        var member = (await accepted.Content.ReadFromJsonAsync<PairResponse>())!;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", member.Tokens.AccessToken);
        using var pairing = await http.PostAsync("api/v1/devices/pairing-codes", null);

        Assert.EndsWith(key, (await pairing.Content.ReadFromJsonAsync<PairingCodeResponse>())!.PairingLink);
    }

    [Fact]
    public async Task BothPortsTheSame_TheServerStillStarts_WithoutHttps_AndSaysWhy()
    {
        var server = Server();

        await server.StartAsync("--HttpsPort", $"{server.HttpPort}");

        Assert.Null((await server.InfoAsync()).HttpsPort);
        Assert.Contains(await WarningsAsync(server), w => w.Contains($"port {server.HttpPort} is already the normal port of this server", StringComparison.Ordinal));
        Assert.Contains("The server runs without encrypted connections", server.Log);
    }

    /// <summary>
    /// A config file from before 5.4, whose server already uses 5443 for plain HTTP. The server is built but not started, so that the test
    /// never takes the port of a real server on this PC.
    /// </summary>
    [Fact]
    public async Task OldConfigFileWithPort5443_IsAccepted_AndHttpsStaysOff()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "old-config")).FullName;
        var configFile = Path.Combine(folder, "config.json");
        await File.WriteAllTextAsync(
            configFile, JsonSerializer.Serialize(new { StorageRoot = Path.Combine(folder, "library"), Port = 5443 }));

        await using var app = ServerHost.Build(
        [
            "--applicationName", "PhotoLibrary.Server", "--environment", "Testing", "--ConfigFile", configFile,
            "--ListenOnNetwork", "false", "--AnnounceOnNetwork", "false", "--MinFreeSpaceGb", "0",
        ]);
        var options = app.Services.GetRequiredService<IOptions<PhotoLibraryOptions>>().Value; // checks the settings
        _ = app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value; // decides about the ports
        var https = app.Services.GetRequiredService<HttpsEndpoint>();

        Assert.Equal((5443, 5443), (options.Port, options.HttpsPort)); // HttpsPort comes from the program's own defaults
        Assert.Null(https.Port);
        Assert.Contains("port 5443 is already the normal port of this server", https.Problem);
    }

    [Theory]
    [InlineData("5080", "70000", "HttpsPort must be between 1 and 65535, or 0")]
    [InlineData("5080", "-1", "HttpsPort must be between 1 and 65535, or 0")]
    public void AWrongHttpsPort_IsRefusedInPlainWords(string port, string httpsPort, string words)
    {
        var error = TestServerFactory.AssertStartFails<Microsoft.Extensions.Options.OptionsValidationException>(new Dictionary<string, string?>
        {
            ["StorageRoot"] = Path.Combine(_root, "wrong-ports"),
            ["Port"] = port,
            ["HttpsPort"] = httpsPort,
        });

        Assert.Contains(words, error.Message);
    }

    [Fact]
    public void DevServer_NeverUsesTheDefaultHttpsPort()
    {
        var folder = Path.GetDirectoryName(typeof(HttpsTests).Assembly.Location)!;

        Assert.Contains("\"HttpsPort\": 0", File.ReadAllText(Path.Combine(folder, "appsettings.Development.json")));
        Assert.Contains("\"HttpsPort\": 5443", File.ReadAllText(Path.Combine(folder, "appsettings.json")));
    }

    [Fact]
    public void Announcement_WithTlsEntry_IsStillReadByOldPhones()
    {
        var id = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        var message = (Message)new Message().Read(new ServerAnnouncement(id, 5090, 5443).Hello(Home.Address));
        var strings = message.Answers.OfType<TXTRecord>().Single().Strings;
        Assert.Equal([$"id={id:N}", "tls=5443"], strings);
        var text = strings.Select(s => s.Split('=', 2))
            .Select(p => new KeyValuePair<string, byte[]?>(p[0], Encoding.ASCII.GetBytes(p[1])))
            .ToList();

        // The rules of the phone app as it is in 0.4.1 and 0.5.0: the same server, the HTTP port.
        var (refusal, endPoints) = AnnouncementRules.Judge(
            new AnnouncementDetails([Home.Address], 5090, text), id, new WifiNetwork(IPAddress.Parse("192.168.1.77"), 24, 1));

        Assert.Equal(Refusal.None, refusal);
        Assert.Equal(new IPEndPoint(Home.Address, 5090), Assert.Single(endPoints));
    }

    private static async Task SetUpAsync(HttpsServer server)
    {
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.HttpPort}/") };
        using var setup = await http.PostAsJsonAsync("api/v1/setup", new SetupRequest { UserName = Admin, Password = Password });
        setup.EnsureSuccessStatusCode();
    }

    private static async Task<HttpClient> AdminClientAsync(HttpsServer server)
    {
        var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.HttpPort}/") };
        using var login = await http.PostAsJsonAsync(
            "api/v1/auth/login", new LoginRequest { UserName = Admin, Password = Password, DeviceName = "HTTPS test" });
        login.EnsureSuccessStatusCode();
        var tokens = await login.Content.ReadFromJsonAsync<TokenResponse>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens!.AccessToken);
        return http;
    }

    /// <summary>What the admin is told, for a server that is set up already.</summary>
    private static async Task<IReadOnlyList<string>> WarningsAsync(HttpsServer server)
    {
        using var probe = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.HttpPort}/") };
        if (!(await probe.GetFromJsonAsync<PhotoLibrary.Contracts.Server.ServerInfoResponse>("api/v1/server/info"))!.SetupDone)
        {
            await SetUpAsync(server);
        }

        using var http = await AdminClientAsync(server);
        return (await http.GetFromJsonAsync<AdminOverviewResponse>("api/v1/admin/overview"))!.Warnings ?? [];
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
