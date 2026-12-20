using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Tests;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>
/// The real server on a real TCP port (Kestrel, on this computer only), with a temp storage folder, the admin account set up and a
/// login. For the one thing the in-memory server cannot show: what happens to a half upload when a REAL connection breaks.
/// </summary>
internal sealed class KestrelServer : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _storageRoot;

    private KestrelServer(WebApplicationFactory<Program> factory, string storageRoot, int port, string accessToken)
    {
        _factory = factory;
        _storageRoot = storageRoot;
        Port = port;
        AccessToken = accessToken;
    }

    public int Port { get; }

    public string AccessToken { get; }

    public string StorageRoot => _storageRoot;

    public static async Task<KestrelServer> StartAsync()
    {
        var port = FreePort();
        var root = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", "backup-kestrel-" + Guid.NewGuid().ToString("N"));

        // The server itself decides where to listen (setting Port, this computer only); the factory only has to start it for real.
        var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = root,
            ["Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["ListenOnNetwork"] = "false",
        });
        factory.UseKestrel(port);
        factory.StartServer();

        using var direct = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
        (await direct.PostAsJsonAsync("api/v1/setup", new SetupRequest { UserName = ApiTestServer.AdminName, Password = ApiTestServer.AdminPassword }))
            .EnsureSuccessStatusCode();
        // The admin has no library (task 4.6d), so the phone's account is a member, made straight in the database.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PhotoLibrary.Data.PhotoLibraryDbContext>().Database.CanConnectAsync();
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<PhotoLibrary.Data.Entities.AppUser>>();
            var member = new PhotoLibrary.Data.Entities.AppUser { Id = Guid.NewGuid(), UserName = ApiTestServer.MemberName };
            Assert.True((await users.CreateAsync(member, ApiTestServer.MemberPassword)).Succeeded);
            Assert.True((await users.AddToRoleAsync(member, Roles.User)).Succeeded);
        }

        var login = await direct.PostAsJsonAsync(
            "api/v1/auth/login",
            new LoginRequest { UserName = ApiTestServer.MemberName, Password = ApiTestServer.MemberPassword, DeviceName = "Test phone" });
        login.EnsureSuccessStatusCode();
        var tokens = await login.Content.ReadFromJsonAsync<TokenResponse>();

        return new KestrelServer(factory, root, port, tokens!.AccessToken);
    }

    /// <summary>A client with the access token that talks to <paramref name="viaPort"/> (this server's port, or a proxy's).</summary>
    public HttpClient NewClient(int viaPort) =>
        new(new BearerHandler(AccessToken) { InnerHandler = new SocketsHttpHandler() })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{viaPort}/"),
        };

    /// <summary>How many times the server answered "start an upload" (its own log, written by the server).</summary>
    public async Task<int> CountUploadStartsInServerLogAsync()
    {
        var logFile = Assert.Single(Directory.GetFiles(Path.Combine(_storageRoot, "logs"), "photolibrary-*.log"));
        await using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var text = await reader.ReadToEndAsync();
        return text.Split('\n').Count(line => line.Contains("HTTP POST /api/v1/uploads responded", StringComparison.Ordinal));
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_storageRoot))
        {
            Directory.Delete(_storageRoot, recursive: true);
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
