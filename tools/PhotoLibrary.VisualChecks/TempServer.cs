using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Sockets;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// A real server on an EMPTY temporary folder, for checks that need a server with no storage folder and no account
/// (the setup wizard). It starts the server that is already built (<c>dotnet build</c> first), with its OWN temp
/// config file, so it never reads or writes the real %ProgramData%\PhotoLibrary\config.json. When it is disposed,
/// the server process is stopped and the whole temp folder is deleted.
/// <code>
/// &lt;repo&gt;\.local\PhotoLibrary.VisualChecks\temp\2.3-&lt;id&gt;\   (see LocalFolders)
///   config.json    { "StorageRoot": "", "Port": 5091 }   (the wizard writes the folder here)
///   storage\       does not exist yet: the wizard makes it
///   server.log     what the server printed
/// </code>
/// </summary>
public sealed class TempServer : IAsyncDisposable
{
    /// <summary>The folder name prefix of the setup wizard check (2.3). Another check gives its own.</summary>
    public const string DefaultPrefix = "2.3-";

    private readonly string _repoRoot;
    private readonly string _prefix;
    private readonly bool _announce;
    private Process _process;
    private StreamWriter _log;

    private TempServer(string folder, Uri address, string repoRoot, Process process, StreamWriter log, string prefix, bool announce)
    {
        Folder = folder;
        Address = address;
        _repoRoot = repoRoot;
        _process = process;
        _log = log;
        _prefix = prefix;
        _announce = announce;
    }

    public string Folder { get; }

    public Uri Address { get; }

    public string ConfigFile => Path.Combine(Folder, "config.json");

    /// <summary>The folder a wizard test chooses as storage. It does not exist until the wizard makes it.</summary>
    public string StorageFolder => Path.Combine(Folder, "storage");

    public string LogFile => Path.Combine(Folder, "server.log");

    /// <summary>The content of the temp config file: no StorageRoot (the wizard chooses it) and the port of the check.</summary>
    public static string BuildConfigJson(int port) => $$"""{ "StorageRoot": "", "Port": {{port}} }""";

    /// <summary>The folder with PhotoLibrary.slnx, searched upwards from <paramref name="startFolder"/> (or the checkout named by PL_CHECK_REPO_ROOT).</summary>
    public static string FindRepoRoot(string startFolder) =>
        FindRepoRoot(startFolder, Environment.GetEnvironmentVariable("PL_CHECK_REPO_ROOT"));

    /// <summary>
    /// For finding out whether a problem is new (4.3 gate): <paramref name="otherCheckout"/> (the variable PL_CHECK_REPO_ROOT) names ANOTHER checkout, for
    /// example a clone of an older commit on a short path. The check then builds and installs THAT checkout's app and starts THAT checkout's server,
    /// while this tool's own code (and its Windows firewall permission, which belongs to this program's path) is the one that runs.
    /// </summary>
    public static string FindRepoRoot(string startFolder, string? otherCheckout)
    {
        if (!string.IsNullOrWhiteSpace(otherCheckout))
        {
            if (!File.Exists(Path.Combine(otherCheckout, "PhotoLibrary.slnx")))
            {
                throw new VisualCheckException($"PL_CHECK_REPO_ROOT is '{otherCheckout}', but there is no PhotoLibrary.slnx in it.");
            }

            return Path.GetFullPath(otherCheckout);
        }

        for (var folder = new DirectoryInfo(startFolder); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new VisualCheckException("Cannot find PhotoLibrary.slnx above the check tool. Run the tool from inside the repository.");
    }

    /// <summary>Starts the server on <paramref name="address"/>'s port and waits until it answers.</summary>
    /// <param name="announce">Only check 4.9: the server announces itself on the real home network.</param>
    /// <exception cref="VisualCheckException">The port is in use, the server is not built, or it did not start.</exception>
    public static async Task<TempServer> StartAsync(
        Uri address, CancellationToken cancellationToken, string prefix = DefaultPrefix, Func<string, int, string>? makeConfigJson = null,
        bool announce = false)
    {
        await EnsurePortIsFreeAsync(address.Port, cancellationToken);

        var repoRoot = FindRepoRoot(AppContext.BaseDirectory);
        var serverDll = Path.Combine(repoRoot, "src", "PhotoLibrary.Server", "bin", "Debug", "net10.0", "PhotoLibrary.Server.dll");
        if (ReadServerExe() is null && !File.Exists(serverDll))
        {
            throw new VisualCheckException("The server is not built. Run 'dotnet build' first, then run this check again.");
        }

        var folder = Path.Combine(LocalFolders.Temp, prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var configFile = Path.Combine(folder, "config.json");
        await File.WriteAllTextAsync(configFile, makeConfigJson?.Invoke(folder, address.Port) ?? BuildConfigJson(address.Port), cancellationToken);

        var (process, log) = StartProcess(repoRoot, configFile, Path.Combine(folder, "server.log"), append: false, announce);
        var server = new TempServer(folder, address, repoRoot, process, log, prefix, announce);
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

    /// <summary>The name of the variable that makes the checks start the self-contained build instead of the Debug build.</summary>
    public const string ServerExeVariable = "PL_SERVER_EXE";

    /// <summary>
    /// The published server (<c>deploy\windows\publish.ps1</c>) when <c>PL_SERVER_EXE</c> names it, else null (the Debug
    /// build is used). A wrong path stops the check at once: it must never quietly test the Debug build instead.
    /// </summary>
    public static string? ReadServerExe()
    {
        var path = Environment.GetEnvironmentVariable(ServerExeVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (!File.Exists(path))
        {
            throw new VisualCheckException($"{ServerExeVariable} names a file that does not exist: {path}. Run deploy/windows/publish.ps1 first.");
        }

        return Path.GetFullPath(path);
    }

    /// <summary>The program and its arguments: <c>dotnet run --no-build</c> (Debug), or the published exe on its own.</summary>
    public static (string Program, IReadOnlyList<string> Arguments, string WorkingDirectory) BuildCommand(
        string repoRoot, string configFile, string? serverExe, bool announce = false)
    {
        // The command line wins over every settings file. Only check 4.9 lets its server announce itself.
        var announcing = announce ? "true" : "false";
        if (serverExe is not null)
        {
            // The content root is the exe's own folder, like the installed service.
            return (serverExe, ["--ConfigFile", configFile, "--AnnounceOnNetwork", announcing, "--HttpsPort", "0"], Path.GetDirectoryName(serverExe)!);
        }

        return ("dotnet",
            ["run", "--project", Path.Combine("src", "PhotoLibrary.Server"), "--no-build", "--no-launch-profile", "--", "--ConfigFile", configFile, "--AnnounceOnNetwork", announcing, "--HttpsPort", "0"],
            repoRoot);
    }

    /// <summary>The ASP.NET Core environment of the temp server: Development for the Debug build, Production for the published exe.</summary>
    public static string EnvironmentFor(string? serverExe) => serverExe is null ? "Development" : "Production";

    /// <summary>Starts the built server with its own config file, and writes what it prints to the log file.</summary>
    private static (Process Process, StreamWriter Log) StartProcess(string repoRoot, string configFile, string logFile, bool append, bool announce)
    {
        var serverExe = ReadServerExe();
        var (program, arguments, workingDirectory) = BuildCommand(repoRoot, configFile, serverExe, announce);
        var startInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        // Development: the server finds the web app's files next to its build. And nothing of this developer's own
        // settings (PHOTOLIBRARY_StorageRoot, ...) may reach the temp server: that would be a real library.
        // The published build runs as Production, like an installed server: nothing of the developer's own settings reaches it.
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = EnvironmentFor(serverExe);
        foreach (var name in startInfo.Environment.Keys.Where(key => key.StartsWith("PHOTOLIBRARY_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            startInfo.Environment.Remove(name);
        }

        var log = new StreamWriter(logFile, append) { AutoFlush = true };
        var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => WriteLine(log, e.Data);
        process.ErrorDataReceived += (_, e) => WriteLine(log, e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return (process, log);
    }

    /// <summary>
    /// Stops the server process and starts a new one with the same config file and folder: like switching the
    /// computer off and on. The new process finds a storage folder in the config file and starts in normal mode.
    /// </summary>
    public async Task RestartAsync(CancellationToken cancellationToken)
    {
        await StopServerAsync();
        await StartServerAsync(cancellationToken);
    }

    /// <summary>The process that was started. With the Debug build it is <c>dotnet run</c>, and the server is its child in the same console.</summary>
    public int ProcessId => _process.Id;

    /// <summary>Waits until the server ended by itself (after a clean stop, see <see cref="Windows.ConsoleStop"/>). False when it did not in time.</summary>
    public async Task<bool> WaitForExitAsync(TimeSpan limit)
    {
        try
        {
            await _process.WaitForExitAsync(new CancellationTokenSource(limit).Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Stops the server process (the config file and the folders stay). Check 4.2 uses it to "unplug the disk" while the server is off.</summary>
    public Task StopServerAsync() => StopProcessAsync();

    /// <summary>
    /// Starts the server again with the same config file and waits until it answers. An answer of 503 counts: that is the
    /// "library not found" mode (task 4.2b), which is a running server too.
    /// </summary>
    public async Task StartServerAsync(CancellationToken cancellationToken)
    {
        (_process, _log) = StartProcess(_repoRoot, ConfigFile, LogFile, append: true, _announce);
        await WaitUntilAnswersAsync(cancellationToken);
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
                // The check is over and the log is closed: nobody needs the last lines.
            }
        }
    }

    private static async Task EnsurePortIsFreeAsync(int port, CancellationToken cancellationToken)
    {
        using var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync("localhost", port, cancellationToken);
        }
        catch (SocketException)
        {
            return; // nothing answers: the port is free
        }

        throw new VisualCheckException(
            $"Something already answers on port {port}. Stop it, or use another port: --server http://localhost:<port>");
    }

    private async Task WaitUntilAnswersAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var giveUpAt = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < giveUpAt)
        {
            if (_process.HasExited)
            {
                throw new VisualCheckException($"The temp server stopped at once (exit code {_process.ExitCode}). {LastLogLines()}");
            }

            try
            {
                using var response = await http.GetAsync(new Uri(Address, "api/v1/server/info"), cancellationToken);
                if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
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

        throw new VisualCheckException($"The temp server did not answer within 90 seconds. {LastLogLines()}");
    }

    private string LastLogLines()
    {
        try
        {
            using var stream = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return "Last log lines: " + string.Join(" | ", reader.ReadToEnd().Split('\n').TakeLast(5).Select(line => line.Trim()));
        }
        catch (IOException)
        {
            return "";
        }
    }

    /// <summary>Stops the server (and the 'dotnet run' that started it) and deletes the temp folder.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopProcessAsync();
        DeleteFolder();
    }

    private async Task StopProcessAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }

            await _process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // Already gone.
        }

        lock (_log)
        {
            _log.Dispose();
        }

        _process.Dispose();
    }

    /// <summary>
    /// True only for a folder this class makes: DIRECTLY in <paramref name="safeParent"/> (the check folder's <c>temp</c> folder,
    /// <see cref="LocalFolders.Temp"/>) and named <c>&lt;prefix&gt;&lt;id&gt;</c> (2.3- for the wizard check, 4.2- for the library check).
    /// Nothing else is ever deleted.
    /// </summary>
    public static bool IsSafeToDelete(string folder, string safeParent, string prefix)
    {
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        var parent = Path.GetFullPath(safeParent).TrimEnd(Path.DirectorySeparatorChar);
        var name = Path.GetFileName(full);
        return string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase)
            && name.StartsWith(prefix, StringComparison.Ordinal)
            && name.Length > prefix.Length;
    }

    // Only ever deletes a folder this class made (see IsSafeToDelete).
    private void DeleteFolder()
    {
        var full = Path.GetFullPath(Folder);
        if (!IsSafeToDelete(full, LocalFolders.Temp, _prefix))
        {
            return;
        }

        // The database file may be released a moment after the process ended.
        for (var attempt = 1; attempt <= 10 && Directory.Exists(full); attempt++)
        {
            try
            {
                Directory.Delete(full, recursive: true);
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(300);
            }
            catch (UnauthorizedAccessException) when (attempt < 10)
            {
                Thread.Sleep(300);
            }
        }
    }
}
