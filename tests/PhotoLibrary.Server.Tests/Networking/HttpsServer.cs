using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Auth;

namespace PhotoLibrary.Server.Tests.Networking;

/// <summary>
/// A REAL server process for the HTTPS tests: its own temp folder, config file and library, free ports, this computer only, nothing
/// announced. <see cref="KillAsync"/> ends it the hard way (like a power cut: nothing is cleaned up).
/// </summary>
internal sealed class HttpsServer : IAsyncDisposable
{
    private readonly ConcurrentQueue<string> _log = new();
    private Process? _process;

    private HttpsServer(string folder, int httpPort, int httpsPort)
    {
        Folder = folder;
        HttpPort = httpPort;
        HttpsPort = httpsPort;
    }

    public string Folder { get; }

    public int HttpPort { get; }

    public int HttpsPort { get; }

    public string Library => Path.Combine(Folder, "library");

    public string KeyFile => Path.Combine(Library, "data", "server-identity.key");

    public string Log => string.Join("\n", _log);

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>A server on a new folder under <paramref name="root"/>, not started yet.</summary>
    public static HttpsServer In(string root, string name) => new(Path.Combine(root, name), FreePort(), FreePort());

    /// <summary>The same folder, config and ports again, or other ports for a second server on the same folder.</summary>
    public HttpsServer SecondOnTheSameFolder() => new(Folder, FreePort(), FreePort());

    /// <summary>The command line of a server in this folder (also used by the tests that run the server inside the test).</summary>
    public string[] Arguments(params string[] extra) =>
    [
        "--environment", "Testing",
        "--ConfigFile", Path.Combine(Folder, "config.json"),
        "--StorageRoot", Library,
        "--Port", $"{HttpPort}",
        "--HttpsPort", $"{HttpsPort}",
        "--ListenOnNetwork", "false",
        "--AnnounceOnNetwork", "false",
        "--MinFreeSpaceGb", "0",
        .. extra,
    ];

    public async Task<HttpsServer> StartAsync(params string[] extra)
    {
        Directory.CreateDirectory(Folder);
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "PhotoLibrary.Server.dll"));
        foreach (var argument in Arguments(extra))
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var name in start.Environment.Keys.Where(key => key.StartsWith("PHOTOLIBRARY_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        _process = new Process { StartInfo = start };
        _process.OutputDataReceived += (_, e) => _log.Enqueue(e.Data ?? "");
        _process.ErrorDataReceived += (_, e) => _log.Enqueue(e.Data ?? "");
        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        var clock = Stopwatch.StartNew();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        while (clock.Elapsed < TimeSpan.FromSeconds(90))
        {
            Assert.False(_process.HasExited, $"The server ended:\n{Log}");
            try
            {
                using var answer = await http.GetAsync($"http://127.0.0.1:{HttpPort}/api/v1/server/info");
                if (answer.IsSuccessStatusCode)
                {
                    return this;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Not listening yet.
            }

            await Task.Delay(200);
        }

        throw new InvalidOperationException($"The server did not answer:\n{Log}");
    }

    public async Task<ServerInfoResponse> InfoAsync()
    {
        using var http = new HttpClient();
        return (await http.GetFromJsonAsync<ServerInfoResponse>($"http://127.0.0.1:{HttpPort}/api/v1/server/info"))!;
    }

    /// <summary>The public key in this library's key file.</summary>
    public async Task<byte[]> SavedPublicKeyAsync()
    {
        using var key = (await ServerKeyStore.LoadOrCreateAsync(KeyFile, CancellationToken.None)).Key;
        return key.ExportSubjectPublicKeyInfo();
    }

    /// <summary>One request over HTTPS: the public key the server showed, after it proved that it has the private half (the TLS handshake).</summary>
    public Task<byte[]> ShownPublicKeyAsync() => ShownPublicKeyAsync(HttpsPort);

    public static async Task<byte[]> ShownPublicKeyAsync(int httpsPort)
    {
        byte[] shown = [];
        using var client = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            {
                shown = certificate!.PublicKey.ExportSubjectPublicKeyInfo();
                return true;
            },
        });
        (await client.GetAsync($"https://127.0.0.1:{httpsPort}/api/v1/server/info")).EnsureSuccessStatusCode();
        return shown;
    }

    /// <summary>How many saved Windows keys of this account carry the name of this library's HTTPS key.</summary>
    public int SavedWindowsKeys()
    {
        var keys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Crypto", "Keys");
        var name = Encoding.Unicode.GetBytes(ServerCertificate.WindowsKeyName(Library));
        var found = 0;
        foreach (var file in Directory.Exists(keys) ? Directory.GetFiles(keys) : [])
        {
            try
            {
                if (File.ReadAllBytes(file).AsSpan().IndexOf(name) >= 0)
                {
                    found++;
                }
            }
            catch (IOException)
            {
                // Another program's key, in use just now.
            }
        }

        return found;
    }

    public async Task KillAsync()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        _process?.Dispose();
        _process = null;
    }

    /// <summary>Ends the server and takes away the Windows key that a killed server leaves behind, so the tests leave nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        await KillAsync();
        if (OperatingSystem.IsWindows())
        {
            var name = ServerCertificate.WindowsKeyName(Library);
            if (CngKey.Exists(name, CngProvider.MicrosoftSoftwareKeyStorageProvider))
            {
                using var key = CngKey.Open(name, CngProvider.MicrosoftSoftwareKeyStorageProvider);
                key.Delete();
            }
        }
    }
}
