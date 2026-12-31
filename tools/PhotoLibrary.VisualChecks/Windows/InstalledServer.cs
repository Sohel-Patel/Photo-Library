using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.VisualChecks.Windows;

/// <summary>What the PhotoLibrary server that is installed on this PC looks like: read before a check and after it (task 5.4h).</summary>
/// <param name="LibraryFiles">Every original and thumbnail with its size and time (path inside the library folder). Only read, never opened.</param>
public sealed record InstalledServer(
    string Version,
    string ProgramSha256,
    string ServiceSettings,
    string FirewallRules,
    string ConfigSha256,
    int Port,
    Guid ServerId,
    string LibraryFolder,
    IReadOnlyDictionary<string, string> LibraryFiles)
{
    /// <summary>What is not as before, in plain words. New photos are fine (a phone may back up meanwhile); a photo that is gone or changed is not.</summary>
    public static IReadOnlyList<string> Differences(InstalledServer before, InstalledServer after)
    {
        var lines = new List<string>();
        void Compare(string what, object was, object now)
        {
            if (!was.Equals(now))
            {
                lines.Add($"{what}: before {was}, now {now}");
            }
        }

        Compare("version", before.Version, after.Version);
        Compare("the server program (SHA-256)", before.ProgramSha256, after.ProgramSha256);
        Compare("the service's settings", before.ServiceSettings, after.ServiceSettings);
        Compare("the firewall rules", before.FirewallRules, after.FirewallRules);
        Compare("config.json (SHA-256)", before.ConfigSha256, after.ConfigSha256);
        Compare("port", before.Port, after.Port);
        Compare("server id (the library)", before.ServerId, after.ServerId);
        Compare("server key (SHA-256)", before.ServerKeySha256, after.ServerKeySha256);
        Compare("library folder", before.LibraryFolder, after.LibraryFolder);
        var gone = before.LibraryFiles.Where(file => !after.LibraryFiles.TryGetValue(file.Key, out var now) || now != file.Value).Select(file => file.Key).ToList();
        if (gone.Count > 0)
        {
            lines.Add($"{gone.Count} file(s) of the library are gone or changed, for example {gone[0]}");
        }

        return lines;
    }

    /// <summary>The SHA-256 of the library's server key file. Empty until it is read: that needs Administrator (the file is closed to others).</summary>
    public string ServerKeySha256 { get; init; } = "";

    /// <summary>Reads the installed server. Throws when it is not there, not running or does not answer: such a server could not be put back as it was.</summary>
    [SupportedOSPlatform("windows")]
    public static async Task<InstalledServer> ReadAsync(bool withLibraryFiles, TimeSpan waitForAnswer, CancellationToken cancellationToken)
    {
        var settings = WindowsMachine.ReadServiceSettings() ?? throw new VisualCheckException("There is no Windows service named PhotoLibrary.");
        if (!File.Exists(InstalledNames.ProgramExe) || !File.Exists(InstalledNames.ConfigFile))
        {
            throw new VisualCheckException($"The installation is not complete: {InstalledNames.ProgramExe} or {InstalledNames.ConfigFile} is missing.");
        }

        var (port, library) = ReadConfig(await File.ReadAllTextAsync(InstalledNames.ConfigFile, cancellationToken));
        var info = await WaitForAnswerAsync(port, waitForAnswer, cancellationToken)
            ?? throw new VisualCheckException($"The installed server does not answer on port {port}.");
        if (info is not { SetupDone: true, StorageReady: true, ServerId: { } serverId })
        {
            throw new VisualCheckException("The installed server is not set up, or its library was not found.");
        }

        return new InstalledServer(
            info.Version,
            await Sha256Async(InstalledNames.ProgramExe, cancellationToken),
            $"start {settings.StartType}, delayed {settings.DelayedAutoStart}, account {settings.Account}, program {settings.ImagePath}, SID type {settings.SidType}, failure flag {settings.FailureFlag}, {settings.Recovery}",
            string.Join(" | ", WindowsMachine.ReadFirewallRules().Concat(WindowsMachine.ReadFirewallRules(InstalledNames.DiscoveryRule))),
            await Sha256Async(InstalledNames.ConfigFile, cancellationToken),
            port,
            serverId,
            library,
            withLibraryFiles ? ListFiles(library) : new Dictionary<string, string>());
    }

    /// <summary>The port and the library folder of a config file.</summary>
    public static (int Port, string Library) ReadConfig(string json)
    {
        using var config = JsonDocument.Parse(json);
        int? port = null;
        string? library = null;
        foreach (var setting in config.RootElement.EnumerateObject())
        {
            if (setting.Name.Equals("Port", StringComparison.OrdinalIgnoreCase))
            {
                port = setting.Value.GetInt32();
            }
            else if (setting.Name.Equals("StorageRoot", StringComparison.OrdinalIgnoreCase))
            {
                library = setting.Value.GetString();
            }
        }

        return string.IsNullOrWhiteSpace(library)
            ? throw new VisualCheckException("The config file of the installed server names no library folder.")
            : (port ?? 5080, library); // no port in the file = the server's own default
    }

    /// <summary>The originals and the thumbnails (not the database and the logs: a running server writes those all the time).</summary>
    public static IReadOnlyDictionary<string, string> ListFiles(string library) =>
        new[] { "library", "thumbs" }.Select(name => Path.Combine(library, name)).Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            .ToDictionary(file => Path.GetRelativePath(library, file), Describe, StringComparer.OrdinalIgnoreCase);

    private static string Describe(string file)
    {
        var info = new FileInfo(file);
        return string.Create(CultureInfo.InvariantCulture, $"{info.Length} bytes, {info.LastWriteTimeUtc:O}");
    }

    public static async Task<string> Sha256Async(string file, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    private static async Task<ServerInfoResponse?> WaitForAnswerAsync(int port, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (await http.GetFromJsonAsync<ServerInfoResponse>($"http://localhost:{port}/api/v1/server/info", cancellationToken) is { StorageReady: true } info)
                {
                    return info;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // Not up yet.
            }

            if (clock.Elapsed > limit)
            {
                return null;
            }

            await Task.Delay(500, cancellationToken);
        }
    }
}

/// <summary>
/// The one-run switch of the checks 4.1 Part B and 4.9 Part B (task 5.4h). Without it both refuse next to an installed server, as always.
/// With it, 4.1 Part B puts the installed server aside and back:
/// <list type="number">
/// <item>it looks for the installer of the SAME version in <c>.local\release-*</c> and checks it against its SHA256SUMS.txt (none: it refuses);</item>
/// <item>it writes down what is installed (<see cref="InstalledServer"/>) and copies config.json, both in <c>.local\installed-server</c>;</item>
/// <item>it uninstalls the server (that keeps the library and the config) and renames <c>%ProgramData%\PhotoLibrary</c> to <see cref="AsideFolder"/>;</item>
/// <item>the check runs as on a PC without PhotoLibrary;</item>
/// <item>always, also after a failure: the folder gets its name back, the old installer runs again, and everything is compared with the notes.</item>
/// </list>
/// The library folder is never written, moved or opened. If the PC was switched off in the middle, <c>--check 4.1-restore</c> does step 5.
/// </summary>
[SupportedOSPlatform("windows")]
public static class InstalledServerKeeper
{
    public const string SwitchVariable = "PL_CHECK_OVER_INSTALLED_SERVER";

    /// <summary>Set only by check 4.1-restore for its own Administrator part: put the server back, and nothing else.</summary>
    public const string RestoreOnlyVariable = "PL_CHECK_41_RESTORE_ONLY";

    public const string RestoreCheckName = "4.1-restore";

    /// <summary>The config folder's name while the check runs. While it exists, what is installed belongs to the check.</summary>
    public static string AsideFolder => InstalledNames.DataFolder + ".before-check-4.1";

    public static string StateFolder => Path.Combine(LocalFolders.Root, "installed-server");

    private static string StateFile => Path.Combine(StateFolder, "state.json");

    private static string SavedConfig => Path.Combine(StateFolder, "config.json");

    private sealed record State(InstalledServer Server, string Installer);

    /// <summary>True only when the variable holds today's date: a variable that was forgotten no longer works tomorrow.</summary>
    public static bool IsAllowed(string? value, DateOnly today) => value?.Trim() == Today(today);

    public static bool IsAllowedNow() => IsAllowed(Environment.GetEnvironmentVariable(SwitchVariable), DateOnly.FromDateTime(DateTime.Now));

    public static string Today(DateOnly today) => today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>True when an earlier run could not put the server back.</summary>
    public static bool IsAside => File.Exists(StateFile) || Directory.Exists(AsideFolder);

    /// <summary>The published installer of a version in <c>.local\release-*</c>, only when its SHA256SUMS.txt names exactly this file.</summary>
    public static string? FindInstaller(string localFolder, string version)
    {
        var name = $"PhotoLibrary-Setup-{version}.exe";
        return Directory.EnumerateDirectories(localFolder, "release-*")
            .SelectMany(folder => Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories))
            .FirstOrDefault(IsAsPublished);
    }

    private static bool IsAsPublished(string installer)
    {
        var sums = Path.Combine(Path.GetDirectoryName(installer)!, "SHA256SUMS.txt");
        if (!File.Exists(sums))
        {
            return false;
        }

        using var stream = File.OpenRead(installer);
        var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        return File.ReadLines(sums).Any(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var sum, var file]
            && file.TrimStart('*') == Path.GetFileName(installer) && sum.Equals(hash, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Steps 1 to 3. False: nothing was changed, and a FAIL line says why.</summary>
    public static async Task<bool> PutAsideAsync(CheckRun run, IReadOnlyList<int> checkPorts, CancellationToken cancellationToken)
    {
        InstalledServer server;
        string? installer;
        try
        {
            server = await InstalledServer.ReadAsync(withLibraryFiles: true, TimeSpan.FromSeconds(15), cancellationToken);
            installer = FindInstaller(LocalFolders.Root, server.Version);
        }
        catch (Exception ex) when (ex is VisualCheckException or IOException or UnauthorizedAccessException or JsonException)
        {
            run.Check(false, "B0a the installed server can be put aside and back (nothing was changed): " + ex.Message);
            return false;
        }

        if (installer is null)
        {
            run.Check(false, $"B0a the installer of the installed version {server.Version} is in .local\\release-* with its SHA256SUMS.txt; without it the server could not be put back (nothing was changed)");
            return false;
        }

        if (checkPorts.Contains(server.Port) || !server.ServiceSettings.Contains($"account {InstalledNames.ServiceAccount},", StringComparison.OrdinalIgnoreCase)
            || !server.ServiceSettings.Contains($"program \"{InstalledNames.ProgramExe}\"", StringComparison.OrdinalIgnoreCase))
        {
            run.Check(false, $"B0a the installed server is installed in the usual way and uses none of the check's ports (nothing was changed): port {server.Port}, {server.ServiceSettings}");
            return false;
        }

        Directory.CreateDirectory(StateFolder);
        File.Copy(InstalledNames.ConfigFile, SavedConfig, overwrite: true);
        try
        {
            await StopInstalledAsync(cancellationToken); // a database at rest can be copied
            server = server with { ServerKeySha256 = await ServerKeyHashAsync(server.LibraryFolder, cancellationToken) };
            var safe = await SafeCopyAsync(server.LibraryFolder, cancellationToken);
            var photos = server.LibraryFiles.Keys.Count(file => file.StartsWith("library" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            run.Check(true, $"B0a a safe copy of config.json, the database and the server key is in {safe}; the library holds {photos} originals");
        }
        catch (Exception ex) when (ex is VisualCheckException or IOException or UnauthorizedAccessException)
        {
            await StartAgainAsync();
            Directory.Delete(StateFolder, recursive: true);
            run.Check(false, "B0a a safe copy of the installed server's data (nothing was changed): " + ex.Message);
            return false;
        }

        await File.WriteAllTextAsync(StateFile, JsonSerializer.Serialize(new State(server, installer)), cancellationToken);
        run.Note($"the installed server: version {server.Version}, port {server.Port}, {server.LibraryFiles.Count} files in its library; it comes back with {installer}");

        var gone = await InstalledProgram.UninstallAsync(Path.Combine(StateFolder, "uninstall-before.log"));
        run.Check(gone && File.Exists(InstalledNames.ConfigFile), $"B0a version {server.Version} is uninstalled for the time of the check; its config and library stay");
        if (!gone)
        {
            return false;
        }

        await RetryAsync(() => Directory.Move(InstalledNames.DataFolder, AsideFolder));
        run.Check(true, $"B0a its config folder waits as {AsideFolder}");
        return true;
    }

    /// <summary>
    /// Stops the service and waits until it is REALLY stopped: <c>sc stop</c> answers while the server is still closing its database, and a copy
    /// made then fails ("used by another process", first real run of 4.1 Part B over an installed server, 2026-12-31). Stopped means: the service
    /// manager says so AND the old process is gone.
    /// </summary>
    public static async Task StopAndWaitAsync(
        Func<Task<ServiceStatus>> query, Func<Task> stop, Func<int, bool> processRuns, TimeSpan limit, TimeSpan pause, CancellationToken cancellationToken)
    {
        var process = (await query()).ProcessId;
        await stop();
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var now = await query();
            if (now.State == ServiceStatus.Stopped && (process == 0 || !processRuns(process)))
            {
                return;
            }

            if (clock.Elapsed > limit)
            {
                throw new VisualCheckException($"the installed service did not stop within {limit.TotalSeconds:0} s ({now})");
            }

            await Task.Delay(pause, cancellationToken);
        }
    }

    [SupportedOSPlatform("windows")]
    private static Task StopInstalledAsync(CancellationToken cancellationToken) => StopAndWaitAsync(
        () => WindowsMachine.QueryServiceAsync(cancellationToken),
        () => WindowsMachine.RunAsync("sc.exe", ["stop", InstalledNames.ServiceName], cancellationToken),
        ProcessRuns,
        TimeSpan.FromSeconds(90),
        TimeSpan.FromMilliseconds(500),
        cancellationToken);

    private static bool ProcessRuns(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false; // no process with that id
        }
    }

    /// <summary>Starts the service again after a copy that failed: a start is refused while a stop is still going on, so it is tried again.</summary>
    [SupportedOSPlatform("windows")]
    private static async Task StartAgainAsync()
    {
        for (var attempt = 1; attempt <= 60; attempt++)
        {
            var (code, _) = await WindowsMachine.RunAsync("sc.exe", ["start", InstalledNames.ServiceName], CancellationToken.None);
            if (code is 0 or 1056) // 1056: it runs already
            {
                return;
            }

            await Task.Delay(1000, CancellationToken.None);
        }
    }

    /// <summary>Step 5. Can be called at any moment and again: it does only what is still missing.</summary>
    public static async Task<bool> PutBackAsync(CheckRun run)
    {
        var none = CancellationToken.None;
        if (!File.Exists(StateFile))
        {
            run.Check(!Directory.Exists(AsideFolder), $"B18 no installed server waits to be put back (else {AsideFolder} is there, but the notes in {StateFolder} are gone)");
            return !Directory.Exists(AsideFolder);
        }

        var state = JsonSerializer.Deserialize<State>(await File.ReadAllTextAsync(StateFile, none))
            ?? throw new VisualCheckException($"{StateFile} cannot be read.");
        try
        {
            if (Directory.Exists(AsideFolder))
            {
                // While the folder waits under its other name, what is installed and what is in the usual folder belongs to the check.
                await InstalledProgram.UninstallAsync(Path.Combine(StateFolder, "uninstall-check.log"));
                await InstalledProgram.DeleteServiceAsync();
                if (Directory.Exists(InstalledNames.DataFolder))
                {
                    await RetryAsync(() => Directory.Delete(InstalledNames.DataFolder, recursive: true));
                }

                await RetryAsync(() => Directory.Move(AsideFolder, InstalledNames.DataFolder));
            }

            if (!File.Exists(InstalledNames.ConfigFile))
            {
                File.Copy(SavedConfig, InstalledNames.ConfigFile);
            }

            if (!await IsInstalledAsync(state.Server))
            {
                var code = await InstalledProgram.InstallAsync(state.Installer, Path.Combine(StateFolder, "install-again.log"), [], none);
                run.Check(code == 0, $"B18 the installer of version {state.Server.Version} ran again (exit code {code})");
            }
            else if ((await WindowsMachine.QueryServiceAsync(none)).State != ServiceStatus.Running)
            {
                await WindowsMachine.RunAsync("sc.exe", ["start", InstalledNames.ServiceName], none);
            }

            var now = await InstalledServer.ReadAsync(withLibraryFiles: true, TimeSpan.FromSeconds(120), none);
            now = now with { ServerKeySha256 = await ServerKeyHashAsync(now.LibraryFolder, none) };
            var differences = InstalledServer.Differences(state.Server, now);
            run.Check(differences.Count == 0,
                $"B18 the server that was installed before is back and answers: version {now.Version}, port {now.Port}, the same config, service, firewall rules, server key and library ({now.LibraryFiles.Count} files)");
            foreach (var line in differences)
            {
                run.Note(line);
            }

            if (differences.Count > 0)
            {
                run.Note($"the notes stay in {StateFolder}");
                return false;
            }

            Directory.Delete(StateFolder, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is VisualCheckException or IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception)
        {
            run.Check(false, "B18 the server that was installed before is back: " + ex.Message);
            run.Note($"Try again: --check {RestoreCheckName}. By hand: rename {AsideFolder} (if it is there) to {InstalledNames.DataFolder}, then run {state.Installer}. The library was not touched.");
            return false;
        }
    }

    private const string KeyFile = "server-identity.key";

    /// <summary>
    /// A copy that stays after the check (<c>.local\installed-server-copy\&lt;date and time&gt;</c>): config.json, the database and the server key.
    /// The key keeps its rights, so only the service can read the copy; an Administrator copies it back with robocopy /B (README, part 9).
    /// </summary>
    private static async Task<string> SafeCopyAsync(string library, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(LocalFolders.Root, "installed-server-copy", DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        File.Copy(InstalledNames.ConfigFile, Path.Combine(folder, "config.json"));
        await RobocopyAsync(Path.Combine(library, "data"), folder, cancellationToken, "library.db*", "/B");
        await RobocopyAsync(Path.Combine(library, "data"), folder, cancellationToken, KeyFile, "/B", "/COPY:DATSO");
        return File.Exists(Path.Combine(folder, "library.db")) && File.Exists(Path.Combine(folder, KeyFile))
            ? folder
            : throw new VisualCheckException($"the database or the server key is missing in the copy {folder}");
    }

    /// <summary>The key file is closed to everyone but the service: it is copied in backup mode, hashed, and the copy deleted at once.</summary>
    private static async Task<string> ServerKeyHashAsync(string library, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(StateFolder, "key-for-hash");
        try
        {
            await RobocopyAsync(Path.Combine(library, "data"), folder, cancellationToken, KeyFile, "/B", "/COPY:DAT");
            return await InstalledServer.Sha256Async(Path.Combine(folder, KeyFile), cancellationToken);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static async Task RobocopyAsync(string from, string to, CancellationToken cancellationToken, string files, params string[] options)
    {
        // robocopy: an exit code below 8 means "copied".
        var (code, output) = await WindowsMachine.RunAsync("robocopy.exe", [from, to, files, .. options, "/R:2", "/W:2"], cancellationToken);
        if (code >= 8)
        {
            throw new VisualCheckException($"robocopy could not copy {files} (exit code {code}): {output.Trim()}");
        }
    }

    private static async Task<bool> IsInstalledAsync(InstalledServer server) =>
        WindowsMachine.ServiceExists() && WindowsMachine.UninstallEntryExists() && File.Exists(InstalledNames.ProgramExe)
        && await InstalledServer.Sha256Async(InstalledNames.ProgramExe, CancellationToken.None) == server.ProgramSha256;

    private static async Task RetryAsync(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
            {
                await Task.Delay(500);
            }
        }
    }
}

/// <summary>Runs the installer and the uninstaller without questions.</summary>
[SupportedOSPlatform("windows")]
public static class InstalledProgram
{
    public static string Uninstaller => Path.Combine(InstalledNames.ProgramFolder, "unins000.exe");

    public static async Task<int> InstallAsync(string installer, string logFile, IReadOnlyList<string> more, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(installer) { UseShellExecute = false };
        foreach (var argument in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", $"/LOG={logFile}" }.Concat(more))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new VisualCheckException("The installer did not start.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        await process.WaitForExitAsync(limit.Token);
        return process.ExitCode;
    }

    /// <summary>Runs the uninstaller and waits until it is really done (it copies itself to TEMP and the first process ends at once).</summary>
    public static async Task<bool> UninstallAsync(string logFile)
    {
        if (!File.Exists(Uninstaller))
        {
            return !WindowsMachine.UninstallEntryExists();
        }

        using (var process = Process.Start(new ProcessStartInfo(Uninstaller)
        {
            ArgumentList = { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", $"/LOG={logFile}" },
            UseShellExecute = false,
        }))
        {
            await process!.WaitForExitAsync(CancellationToken.None);
        }

        var giveUpAt = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < giveUpAt)
        {
            if (!WindowsMachine.UninstallEntryExists() && !WindowsMachine.ServiceExists() && !File.Exists(Uninstaller))
            {
                await Task.Delay(1000, CancellationToken.None); // the last files and the folder
                return true;
            }

            await Task.Delay(500, CancellationToken.None);
        }

        return false;
    }

    /// <summary>Only for a service that an uninstaller left behind.</summary>
    public static async Task DeleteServiceAsync()
    {
        if (!WindowsMachine.ServiceExists())
        {
            return;
        }

        await WindowsMachine.RunAsync("sc.exe", ["stop", InstalledNames.ServiceName], CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(5));
        await WindowsMachine.RunAsync("sc.exe", ["delete", InstalledNames.ServiceName], CancellationToken.None);
    }
}
