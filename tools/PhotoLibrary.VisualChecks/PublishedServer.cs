using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// A Release build of the server (<c>dotnet publish -c Release</c>) on a TEMPORARY COPY of the dev library, on a free
/// port, for check 2.4's big-library step: the Phase 2 gate ("scrolls smoothly") is judged on a Release build.
/// It never opens <c>.devdata</c> itself (see <see cref="StorageCopy"/>). The Production environment and its own
/// config file: nothing of this developer's settings and nothing of the real %ProgramData% config is read.
/// When it is disposed the process tree is stopped and the whole temp folder (copy and publish output) is deleted.
/// </summary>
public sealed class PublishedServer : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StreamWriter _log;

    private PublishedServer(StorageCopy copy, Uri address, Process process, StreamWriter log)
    {
        Copy = copy;
        Address = address;
        _process = process;
        _log = log;
    }

    public StorageCopy Copy { get; }

    public Uri Address { get; }

    /// <summary>After <see cref="DisposeAsync"/>: the process (and its children) had ended.</summary>
    public bool ProcessGone { get; private set; }

    /// <summary>After <see cref="DisposeAsync"/>: nothing answered on the port any more.</summary>
    public bool PortFree { get; private set; }

    /// <summary>After <see cref="DisposeAsync"/>: the temp folder (copy and publish output) was deleted.</summary>
    public bool FolderDeleted { get; private set; }

    /// <summary>
    /// A port nobody uses now: the operating system picks it (port 0). Never the dev server's port, because that one
    /// is in use while a check runs.
    /// </summary>
    public static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>
    /// The command line of the published server: its own config file, the copy as storage, the free port, and only on
    /// this computer (no network: no firewall question, no phone can reach it).
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(string serverDll, string configFile, string storageRoot, int port) =>
    [
        serverDll,
        "--ConfigFile", configFile,
        "--StorageRoot", storageRoot,
        "--Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "--ListenOnNetwork", "false",
        "--HttpsPort", "0", // never the port of a real server on this PC (task 5.4b)
        "--AnnounceOnNetwork", "false",
    ];

    /// <summary>
    /// Copies the dev library, publishes a Release build into the same temp folder and starts it on a free port.
    /// <paramref name="say"/> gets a line before each slow part.
    /// </summary>
    /// <exception cref="VisualCheckException">The copy, the publish or the start failed (the temp folder is deleted then).</exception>
    public static async Task<PublishedServer> StartAsync(string repoRoot, string devLibrary, Action<string> say, CancellationToken cancellationToken)
    {
        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            say($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        var copy = await StorageCopy.CreateAsync(devLibrary, StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck24, cancellationToken);
        say($"copied the dev library ({copy.Files} files, {copy.Bytes / 1024.0 / 1024.0:0.0} MB) to {copy.Folder}");
        try
        {
            await File.WriteAllTextAsync(copy.ConfigFile, "{ }", cancellationToken);

            say("publishing a Release build of the server (dotnet publish -c Release): this takes a while...");
            var watch = Stopwatch.StartNew();
            await PublishAsync(repoRoot, copy, cancellationToken);
            say($"published in {watch.Elapsed.TotalSeconds:0} s");

            var port = FindFreePort();
            var address = new Uri($"http://localhost:{port}/");
            var (process, log) = StartProcess(copy, port);
            var server = new PublishedServer(copy, address, process, log);
            try
            {
                await server.WaitUntilAnswersAsync(cancellationToken);
                return server;
            }
            catch
            {
                await server.DisposeAsync();
                throw;
            }
        }
        catch
        {
            copy.Delete(); // the temp folder is gone before the error is reported (deleting it twice is harmless)
            throw;
        }
    }

    private static async Task PublishAsync(string repoRoot, StorageCopy copy, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[]
        {
            "publish", Path.Combine("src", "PhotoLibrary.Server"), "-c", "Release", "-o", copy.PublishFolder, "--nologo",
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(copy.Folder, "publish.log"), await output + await errors, cancellationToken);

        if (process.ExitCode != 0)
        {
            var lines = (await output).Split('\n').Where(line => line.Contains("error", StringComparison.OrdinalIgnoreCase)).Take(3);
            throw new VisualCheckException($"dotnet publish failed (exit code {process.ExitCode}). {string.Join(" | ", lines.Select(l => l.Trim()))}");
        }
    }

    private static (Process Process, StreamWriter Log) StartProcess(StorageCopy copy, int port)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = copy.PublishFolder, // the content root: the web app's files are found next to the server
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var serverDll = Path.Combine(copy.PublishFolder, "PhotoLibrary.Server.dll");
        foreach (var argument in BuildArguments(serverDll, copy.ConfigFile, copy.StorageRoot, port))
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Production, like an installed server. Nothing of this developer's own settings may reach it.
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        startInfo.Environment.Remove("DOTNET_ENVIRONMENT");
        foreach (var name in startInfo.Environment.Keys.Where(key => key.StartsWith("PHOTOLIBRARY_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            startInfo.Environment.Remove(name);
        }

        var log = new StreamWriter(copy.LogFile, append: false) { AutoFlush = true };
        var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => WriteLine(log, e.Data);
        process.ErrorDataReceived += (_, e) => WriteLine(log, e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return (process, log);
    }

    private static void WriteLine(StreamWriter log, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (log)
        {
            try
            {
                log.WriteLine(line);
            }
            catch (ObjectDisposedException)
            {
                // Stopped: nobody needs the last lines.
            }
        }
    }

    private async Task WaitUntilAnswersAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var giveUpAt = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < giveUpAt)
        {
            if (_process.HasExited)
            {
                throw new VisualCheckException($"Release server did not start: it stopped at once (exit code {_process.ExitCode}). {LastLogLines()}");
            }

            try
            {
                var info = await http.GetFromJsonAsync<ServerInfoResponse>(new Uri(Address, "api/v1/server/info"), cancellationToken);
                if (info is not null)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                // Not up yet.
            }

            await Task.Delay(250, cancellationToken);
        }

        throw new VisualCheckException($"Release server did not start: no answer within 90 seconds. {LastLogLines()}");
    }

    private string LastLogLines()
    {
        try
        {
            using var stream = new FileStream(Copy.LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return "Last log lines: " + string.Join(" | ", reader.ReadToEnd().Split('\n').TakeLast(5).Select(line => line.Trim()));
        }
        catch (IOException)
        {
            return "";
        }
    }

    /// <summary>Stops the server and its child processes, checks the port is free, and deletes the temp folder.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }

            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await _process.WaitForExitAsync(wait.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // Already gone (or it would not stop: then ProcessGone stays false).
        }

        ProcessGone = HasExited(_process);
        lock (_log)
        {
            _log.Dispose();
        }

        _process.Dispose();
        PortFree = await NothingAnswersAsync(Address.Port);
        FolderDeleted = Copy.Delete();
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static async Task<bool> NothingAnswersAsync(int port)
    {
        using var tcp = new TcpClient();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await tcp.ConnectAsync("localhost", port, timeout.Token);
            return false;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return true;
        }
    }
}
