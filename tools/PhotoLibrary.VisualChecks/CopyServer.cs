using System.Security.Cryptography;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Sockets;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// The server that is already built (Debug, <c>dotnet build</c> first; or the published exe when <c>PL_SERVER_EXE</c> names it,
/// so a check can prove a Release-only break, as in 0.2.0) on a TEMPORARY COPY of the dev library
/// (<see cref="StorageCopy"/>), on a free port, for checks that delete things (check 2.6). It has its own config file,
/// listens on this computer only, and <b>refuses to start</b> unless its storage root is inside
/// the check folder <c>PhotoLibrary.VisualChecks</c> (<see cref="StorageCopy.DefaultParent"/>): whatever a check does to the library, it can never reach <c>.devdata</c>.
/// When it is disposed the process tree is stopped, the port is checked, and the whole temp folder is deleted.
/// </summary>
public sealed class CopyServer : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StreamWriter _log;
    private bool _stopped;

    // internal: the tests of this tool start a harmless process instead of a real server (see InternalsVisibleTo in the project file).
    internal CopyServer(StorageCopy copy, Uri address, Process process, StreamWriter log, string logFile)
    {
        Copy = copy;
        Address = address;
        _process = process;
        _log = log;
        LogFile = logFile;
    }

    /// <summary>What this server printed. A second server on the same copy has its own file (<see cref="StorageCopy.NextLogFile"/>).</summary>
    public string LogFile { get; }

    public StorageCopy Copy { get; }

    public Uri Address { get; }

    /// <summary>After <see cref="DisposeAsync"/>: the process (and its children) had ended.</summary>
    public bool ProcessGone { get; private set; }

    /// <summary>After <see cref="DisposeAsync"/>: nothing answered on the port any more.</summary>
    public bool PortFree { get; private set; }

    /// <summary>After <see cref="DisposeAsync"/>: the temp folder (copy, config, log) was deleted.</summary>
    public bool FolderDeleted { get; private set; }

    /// <summary>
    /// The safety rule: the storage root must lie INSIDE <paramref name="tempParent"/> (normally
    /// <see cref="StorageCopy.DefaultParent"/>). Not the folder itself, and not a path that only looks like it
    /// ("..\", another folder whose name starts the same).
    /// </summary>
    /// <exception cref="VisualCheckException">The storage root is somewhere else.</exception>
    public static void EnsureInsideTempFolder(string storageRoot, string tempParent)
    {
        var parent = Path.GetFullPath(tempParent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var root = Path.GetFullPath(storageRoot);
        if (!root.StartsWith(parent, StringComparison.OrdinalIgnoreCase) || root.Length == parent.Length)
        {
            throw new VisualCheckException(
                $"The copy server refuses to start: its storage root {root} is not inside {parent.TrimEnd(Path.DirectorySeparatorChar)}.");
        }
    }

    /// <summary>
    /// The command line: the built server dll, its own config file, the copy as storage, the free port, this computer
    /// only (no network: no firewall question, no phone can reach it), then <paramref name="extra"/> (for example
    /// <c>--AssetPageSize 5</c>).
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(string configFile, string storageRoot, int port, IEnumerable<string> extra) =>
    [
        "--ConfigFile", configFile,
        "--StorageRoot", storageRoot,
        "--Port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "--ListenOnNetwork", "false",
        "--HttpsPort", "0", // never the port of a real server on this PC (task 5.4b)
        "--AnnounceOnNetwork", "false", // a copy has the same server id as the real one
        // An invite (like a pairing code) needs an address a phone could use, and this server listens on this computer only: without one the
        // admin cannot make an invite (409). The check never uses this address; a check that wants another one passes its own in extra (the last one wins).
        "--PairingAddresses:0", $"http://127.0.0.1:{port.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
        .. extra,
    ];

    /// <summary>The copy's own config file: empty, or with the <c>LibraryId</c> of the copy's marker (task 4.2c).</summary>
    public static string ConfigText(string? libraryId) =>
        libraryId is null ? "{ }" : $"{{ \"LibraryId\": \"{libraryId}\" }}";

    /// <summary>Starts the built server on <paramref name="copy"/>'s storage and waits until it answers.</summary>
    /// <param name="extraArguments">More command-line settings, such as <c>["--AssetPageSize", "5"]</c>.</param>
    /// <exception cref="VisualCheckException">The storage root is not in the temp folder, the server is not built, or it did not start.</exception>
    /// <param name="libraryId">
    /// Task 4.2c: when given, the config file is written with this <c>LibraryId</c> (a copy's marker id), so a MISSING library folder
    /// is a refusal ("library not found" mode) and not a new library. Without it the config is empty, as always.
    /// </param>
    /// <param name="acceptLibraryNotFound">
    /// Task 4.2c: the server counts as started when <c>server/info</c> answers 503 (the "library not found" mode), not only 200.
    /// </param>
    /// <param name="port">Task 4.9f: exactly this port (one that the firewall lets a phone reach); nothing may answer there. Without it a free one.</param>
    public static async Task<CopyServer> StartAsync(
        string repoRoot, StorageCopy copy, IEnumerable<string> extraArguments, CancellationToken cancellationToken,
        string? libraryId = null, bool acceptLibraryNotFound = false, int? port = null)
    {
        EnsureInsideTempFolder(copy.StorageRoot, StorageCopy.DefaultParent);

        var serverExe = TempServer.ReadServerExe();
        var serverDll = Path.Combine(repoRoot, "src", "PhotoLibrary.Server", "bin", "Debug", "net10.0", "PhotoLibrary.Server.dll");
        if (serverExe is null && !File.Exists(serverDll))
        {
            throw new VisualCheckException("The server is not built. Run 'dotnet build' first, then run this check again.");
        }

        await File.WriteAllTextAsync(copy.ConfigFile, ConfigText(libraryId), cancellationToken);

        if (port is { } wanted && !await NothingAnswersAsync(wanted))
        {
            throw new VisualCheckException($"Something already answers on port {wanted}. Stop it, then run this check again.");
        }

        var ownPort = port ?? PublishedServer.FindFreePort();
        var address = new Uri($"http://localhost:{ownPort}/");
        var logFile = copy.NextLogFile();
        var (process, log) = StartProcess(repoRoot, logFile, BuildArguments(copy.ConfigFile, copy.StorageRoot, ownPort, extraArguments), serverExe);
        var server = new CopyServer(copy, address, process, log, logFile);
        try
        {
            await server.WaitUntilAnswersAsync(acceptLibraryNotFound, cancellationToken);
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The program and its arguments (like <see cref="TempServer.BuildCommand"/>): <c>dotnet run --no-build</c> of the Debug build, or,
    /// when <paramref name="serverExe"/> is given (the variable <c>PL_SERVER_EXE</c>), the published self-contained exe on its own,
    /// started from its own folder like the installed service. The server's arguments are the same for both.
    /// </summary>
    public static (string Program, IReadOnlyList<string> Arguments, string WorkingDirectory) BuildCommand(
        string repoRoot, IReadOnlyList<string> serverArguments, string? serverExe)
    {
        if (serverExe is not null)
        {
            return (serverExe, serverArguments, Path.GetDirectoryName(serverExe)!);
        }

        return ("dotnet",
            ["run", "--project", Path.Combine("src", "PhotoLibrary.Server"), "--no-build", "--no-launch-profile", "--", .. serverArguments],
            repoRoot);
    }

    // Like TempServer: the Debug build runs as Development (the web app's files are found next to the build), the published exe as
    // Production (like an installed server), and nothing of this developer's own PHOTOLIBRARY_ settings: that could point it at the real library.
    private static (Process Process, StreamWriter Log) StartProcess(string repoRoot, string logFile, IReadOnlyList<string> arguments, string? serverExe)
    {
        var (program, programArguments, workingDirectory) = BuildCommand(repoRoot, arguments, serverExe);
        var startInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in programArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = TempServer.EnvironmentFor(serverExe);
        foreach (var name in startInfo.Environment.Keys.Where(key => key.StartsWith("PHOTOLIBRARY_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            startInfo.Environment.Remove(name);
        }

        var log = new StreamWriter(logFile, append: false) { AutoFlush = true };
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

    private async Task WaitUntilAnswersAsync(bool acceptLibraryNotFound, CancellationToken cancellationToken)
    {
        // The trash purge's first pass runs before the server accepts requests, so a copy with leftovers can take a moment.
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var giveUpAt = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < giveUpAt)
        {
            if (_process.HasExited)
            {
                throw new VisualCheckException($"The copy server stopped at once (exit code {_process.ExitCode}). {LastLogLines()}");
            }

            try
            {
                using var response = await http.GetAsync(new Uri(Address, "api/v1/server/info"), cancellationToken);
                if (response.IsSuccessStatusCode
                    && await response.Content.ReadFromJsonAsync<ServerInfoResponse>(cancellationToken) is not null)
                {
                    return;
                }

                if (acceptLibraryNotFound && response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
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

        throw new VisualCheckException($"The copy server did not answer within 90 seconds. {LastLogLines()}");
    }

    /// <summary>The lines the server has printed so far (empty if the log cannot be read).</summary>
    public IReadOnlyList<string> ReadLog()
    {
        try
        {
            using var stream = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// The lines that were written after an earlier <see cref="ReadLog"/>. The last piece of that earlier reading was the empty (or half) line after the last
    /// line break, so the first new line stands in its place: "skip as many as before" would lose it (found in gate 4.9f).
    /// </summary>
    public static IEnumerable<string> LinesAfter(IReadOnlyList<string> earlier, IReadOnlyList<string> now) => now.Skip(Math.Max(0, earlier.Count - 1));

    private string LastLogLines() =>
        "Last log lines: " + string.Join(" | ", ReadLog().TakeLast(5).Select(line => line.Trim()));

    /// <summary>Stops the server and its child processes, checks the port is free, and deletes the temp folder.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopKeepingCopyAsync();
        DeleteSavedWindowsKey(Copy.StorageRoot);
        FolderDeleted = Copy.Delete();
    }

    /// <summary>A server that is ended and not asked to stop leaves Windows' copy of its key (task 5.4b). Does nothing for a server without HTTPS.</summary>
    internal static void DeleteSavedWindowsKey(string storageRoot)
    {
        var name = PhotoLibrary.Core.Auth.ServerCertificate.WindowsKeyName(storageRoot);
        if (OperatingSystem.IsWindows() && CngKey.Exists(name, CngProvider.MicrosoftSoftwareKeyStorageProvider))
        {
            using var key = CngKey.Open(name, CngProvider.MicrosoftSoftwareKeyStorageProvider);
            key.Delete();
        }
    }

    /// <summary>
    /// Stops the server and its child processes and checks the port is free, but KEEPS the copy (its folder, database and
    /// files), so a second server can start on it (check 2.7: first without FFmpeg, then with). Afterwards
    /// <see cref="ProcessGone"/> and <see cref="PortFree"/> tell how it went. Does nothing when the server is already stopped.
    /// </summary>
    public async Task StopKeepingCopyAsync()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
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

    // The process tree is killed, but Windows may close the last socket a moment later (the child of "dotnet run" ends after
    // its parent). So: free means "nothing answered" at least once within 10 seconds (found by check 2.7, where a
    // one-time look right after the stop saw the old server for the last time).
    private static async Task<bool> NothingAnswersAsync(int port)
    {
        var giveUpAt = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            using var tcp = new TcpClient();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await tcp.ConnectAsync("localhost", port, timeout.Token);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                return true;
            }

            if (DateTime.UtcNow >= giveUpAt)
            {
                return false;
            }

            await Task.Delay(500);
        }
    }
}
