using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>Adds the access token to every request, like the app's chain does. A request that already has one keeps it.</summary>
internal sealed class BearerHandler(string? token) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (token is not null && request.Headers.Authorization is null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// The REAL server (the whole program, in memory, with a temp storage folder and its own database) with the admin account set up,
/// and an <see cref="HttpClient"/> that logs in like the app does and goes through a pretend network (<see cref="Faults"/>).
/// <see cref="RestartAsync"/> stops the server and starts a new one on the SAME storage folder, with a new client: what a server
/// restart looks like to the phone.
/// </summary>
internal sealed class RealServer : IAsyncDisposable
{
    private readonly IDictionary<string, string?>? _settings;
    private readonly Action<IServiceCollection>? _configureServices;
    private readonly string _storageRoot;
    private string _accessToken = "";

    private RealServer(string storageRoot, IDictionary<string, string?>? settings, Action<IServiceCollection>? configureServices, ApiTestServer server)
    {
        _storageRoot = storageRoot;
        _settings = settings;
        _configureServices = configureServices;
        Server = server;
        Http = new HttpClient();
        StableHttp = new HttpClient(new ForwardingHandler(() => Http)) { BaseAddress = new Uri("http://localhost/"), Timeout = Timeout.InfiniteTimeSpan };
    }

    public ApiTestServer Server { get; private set; }

    public FaultState Faults { get; } = new();

    /// <summary>A client with the access token that goes through <see cref="Faults"/>. A new one after every restart.</summary>
    public HttpClient Http { get; private set; }

    /// <summary>
    /// A client that stays the same across <see cref="RestartAsync"/> (it always sends through the newest <see cref="Http"/>): what the
    /// engine gets, because the app gives it ONE client for the whole run, and the app's chain logs in again by itself after a restart.
    /// </summary>
    public HttpClient StableHttp { get; }

    public string StorageRoot => _storageRoot;

    public static async Task<RealServer> StartAsync(IDictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", "backup-" + Guid.NewGuid().ToString("N"));
        var server = new ApiTestServer(root, settings, configureServices);
        var real = new RealServer(root, settings, configureServices, server);
        real._accessToken = (await server.SetupAndLoginAsync()).AccessToken;
        real.Http = real.NewClient(real._accessToken);
        return real;
    }

    /// <summary>Another client for the same server, with this token (null: no token at all). Same pretend network.</summary>
    public HttpClient NewClient(string? accessToken) =>
        Server.Factory.CreateDefaultClient(new BearerHandler(accessToken), new FaultHandler(Faults));

    /// <summary>Stops the server and starts it again on the same storage folder. Half uploads and the database stay; every connection is new.</summary>
    public async Task RestartAsync()
    {
        Http.Dispose();
        await Server.DisposeAsync();
        Server = new ApiTestServer(_storageRoot, _settings, _configureServices);
        _accessToken = (await Server.LoginOkAsync()).AccessToken;
        Http = NewClient(_accessToken);
    }

    public async ValueTask DisposeAsync()
    {
        StableHttp.Dispose();
        Http.Dispose();
        await Server.DisposeAsync();
        if (Directory.Exists(_storageRoot))
        {
            Directory.Delete(_storageRoot, recursive: true);
        }
    }
}

/// <summary>Made-up photos for the upload tests: valid small JPEGs (the server checks the type), every seed another file, any size.</summary>
internal static class Photos
{
    public static byte[] Make(int seed, int size = 300)
    {
        var start = TestFiles.Jpeg($"2024:07:{(seed % 28) + 1:00} {(seed / 28 % 24):00}:30:00");
        if (size <= start.Length)
        {
            return start;
        }

        // The rest comes after the end-of-image marker of the JPEG: the file stays a JPEG for the server, and is different for every seed.
        var bytes = new byte[size];
        start.CopyTo(bytes, 0);
        new Random(seed).NextBytes(bytes.AsSpan(start.Length));
        return bytes;
    }

    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>What the app's phone side gives the tus client: a stream of the file that starts at the offset.</summary>
    public static Func<long, CancellationToken, Task<Stream>> OpenFrom(byte[] bytes, Action<long>? opened = null) =>
        (offset, _) =>
        {
            opened?.Invoke(offset);
            return Task.FromResult<Stream>(new MemoryStream(bytes, (int)offset, bytes.Length - (int)offset, writable: false));
        };
}

/// <summary>Sends every request through whatever client the function gives now.</summary>
internal sealed class ForwardingHandler(Func<HttpClient> current) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // A request can be sent only once, so the other client gets a copy (the same headers and the same body).
        var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Content = request.Content, Version = request.Version };
        foreach (var header in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return current().SendAsync(copy, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }
}
