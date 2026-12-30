using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.VisualChecks.Accounts;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.1 (Windows service + installer), check "4.1".
/// <para>
/// <b>Part A</b> (no Administrator, every run): the published self-contained server (<c>deploy\windows\publish.ps1</c>) is started from
/// its own folder with a temp <c>--ConfigFile</c>, on a free port, only on this computer, and once more from ANOTHER folder: a published
/// build reads its settings and web app from its program folder wherever it is started (task 4.1d). Setup mode and then normal mode: <c>server/info</c> answers with the right version, the web app loads at desktop and phone
/// size, no console errors, and the exe writes nothing into its own folder or into %ProgramData%. Step A6 (task 4.8c): started with a
/// PATH that has no FFmpeg, the server uses the one in its own <c>ffmpeg</c> folder and makes the picture of an uploaded video
/// (the test video is made with the ffmpeg and ffprobe on this computer's PATH).
/// </para>
/// <para>
/// <b>Part B</b> (installs the real service): only with <c>PL_CHECK_41_OWNER_PRESENT=1</c>, because it needs the owner to click Yes on the
/// UAC prompt. The check then starts itself again as Administrator (check <c>4.1-service</c>, see <see cref="InstalledServiceCheck"/>) and
/// shows its lines here. Without the variable Part B is "skipped: needs the owner", and the run is not a full gate run of task 4.1.
/// </para>
/// </summary>
public sealed class WindowsServiceCheck : IVisualCheck
{
    public const string OwnerPresentVariable = "PL_CHECK_41_OWNER_PRESENT";

    public string Name => "4.1";

    public string Description =>
        $"Windows server: A the published exe on a temp config; B ({OwnerPresentVariable}=1, UAC prompt) installs the real service on port {InstalledServiceCheck.Port}, tests it and removes it";

    public bool NeedsLogin => false;

    /// <summary>True when the person said they are at the PC to accept the UAC prompt (the variable is exactly "1").</summary>
    public static bool OwnerIsPresent(string? value) => value?.Trim() == "1";

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            run.Skip("Check 4.1 is about the Windows service and runs only on Windows");
            return;
        }

        var repo = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        Console.WriteLine("----- Part A: the published server, no installation -----");
        await PartAAsync(run, repo, cancellationToken);
        run.CheckBrowserErrors();

        Console.WriteLine();
        Console.WriteLine("----- Part B: the installed Windows service (needs the owner and Administrator) -----");
        if (!OwnerIsPresent(Environment.GetEnvironmentVariable(OwnerPresentVariable)))
        {
            run.Skip($"Part B: skipped: needs the owner (set {OwnerPresentVariable}=1 when you are at the PC to click Yes on the UAC prompt). "
                + "This run is NOT a full gate run of task 4.1");
            return;
        }

        if (WindowsMachine.IsAdministrator())
        {
            run.Note("this check already runs as Administrator: Part B runs in this process");
            await InstalledServiceCheck.RunPartBAsync(run, repo, cancellationToken);
            return;
        }

        // The Administrator part does not get this program's variables, so the one-run switch is passed on in its command line.
        IReadOnlyDictionary<string, string>? variables = null;
        if (WindowsMachine.ServiceExists() && InstalledServerKeeper.IsAllowedNow())
        {
            run.Note($"{InstalledServerKeeper.SwitchVariable} is today's date: the installed server is put aside for the check (it is off for about 15 minutes) and put back at the end");
            variables = new Dictionary<string, string> { [InstalledServerKeeper.SwitchVariable] = InstalledServerKeeper.Today(DateOnly.FromDateTime(DateTime.Now)) };
        }

        await RunElevatedAsync(run, repo, variables, cancellationToken);
    }

    // ---------- Part A ----------

    private static async Task PartAAsync(CheckRun run, string repo, CancellationToken cancellationToken)
    {
        var version = ReleaseFiles.ReadVersion(repo);
        var exe = ReleaseFiles.PublishedExe(repo);
        if (!File.Exists(exe))
        {
            run.Check(false, $"A0 the published server exists ({exe}); run deploy\\windows\\publish.ps1 first");
            return;
        }

        run.Check(ReleaseFiles.HasVersion(exe, version), $"A0 the published exe is version {version} (Directory.Build.props); else run publish.ps1 again");

        var exeFolder = Path.GetDirectoryName(exe)!;
        var exeFilesBefore = ListFiles(exeFolder);
        var dataFolderBefore = ListFiles(InstalledNames.DataFolder);

        StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        var temp = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck41);
        try
        {
            var port = PublishedServer.FindFreePort();
            var httpsPort = PublishedServer.FindFreePort(); // never the default 5443: the family's server may have it (task 5.4b)
            var address = new Uri($"http://localhost:{port}/");
            run.Note($"temp folder {temp.Folder}, port {port} (this computer only)");

            // Setup mode: no storage folder in the config file.
            await File.WriteAllTextAsync(temp.ConfigFile, BuildPartAConfig("", port, httpsPort), cancellationToken);
            await using (var server = await ExeServer.StartAsync(exe, temp.ConfigFile, exeFolder, address, temp.LogFile, cancellationToken))
            {
                var info = server.Info;
                run.Check(info.Version == version, $"A1 server/info answers with version {version} (got {info.Version})");
                run.Check(!info.StorageReady && !info.SetupDone, "A1 a config file with no storage folder: setup mode (StorageReady and SetupDone are false)");
                await WebAppAsync(run, address, "desktop", 1280, 800, false, "Where should your photos be kept?", "A2", cancellationToken);
                await WebAppAsync(run, address, "phone", 390, 844, true, "Where should your photos be kept?", "A2", cancellationToken);
            }

            // Normal mode: the same exe on a storage folder (an empty, new library; the wizard's step 2 shows).
            await File.WriteAllTextAsync(temp.ConfigFile, BuildPartAConfig(temp.StorageRoot, port, httpsPort), cancellationToken);
            await using (var server = await ExeServer.StartAsync(exe, temp.ConfigFile, exeFolder, address, temp.NextLogFile(), cancellationToken))
            {
                var info = server.Info;
                run.Check(info.StorageReady && !info.SetupDone && info.ServerId is not null,
                    "A3 with a storage folder: normal mode (StorageReady, a ServerId, no account yet)");
                await WebAppAsync(run, address, "desktop", 1280, 800, false, "Where should your photos be kept?", "A3", cancellationToken, fixedFolder: true);
                await HttpsAsync(run, info, temp.StorageRoot, httpsPort, cancellationToken);
            }

            // Started from ANOTHER folder (a shortcut, a command prompt): a published build must still find its settings and web app in its
            // own folder (task 4.1d; before the fix it stopped at once with "ShutdownTimeoutSeconds ... is 0").
            try
            {
                await using var server = await ExeServer.StartAsync(exe, temp.ConfigFile, temp.Folder, address, temp.NextLogFile(), cancellationToken);
                run.Check(server.Info.StorageReady && server.Info.Version == version,
                    $"A3b started from another folder ({temp.Folder}): it reads its own settings and answers (version {server.Info.Version})");
                await WebAppAsync(run, address, "desktop-other-folder", 1280, 800, false, "Where should your photos be kept?", "A3b", cancellationToken, fixedFolder: true);
            }
            catch (VisualCheckException ex)
            {
                run.Check(false, "A3b started from another folder, it reads its own settings and answers");
                run.Note(ex.Message);
            }

            await OwnFfmpegAsync(run, exe, temp, port, address, cancellationToken);

            run.Check(File.Exists(Path.Combine(temp.StorageRoot, "data", "library.db")), "A4 the new library (its database) is in the temp storage folder");
            var logs = string.Join("\n", Directory.GetFiles(temp.Folder, "server*.log").Select(File.ReadAllText));
            var badLines = logs.Split('\n').Where(line => line.Contains(" ERR]", StringComparison.Ordinal) || line.Contains(" FTL]", StringComparison.Ordinal)).ToList();
            run.Check(badLines.Count == 0, "A4 the server log has no error lines");
            foreach (var line in badLines.Take(5))
            {
                run.Note(line.Trim());
            }

            run.Check(SameFiles(exeFilesBefore, ListFiles(exeFolder)), "A4 nothing was added to or changed in the exe's own folder");
            run.Check(SameFiles(dataFolderBefore, ListFiles(InstalledNames.DataFolder)),
                $@"A4 nothing was written into {InstalledNames.DataFolder} (not a service: no start-up log, the temp config file only)");
        }
        finally
        {
            CopyServer.DeleteSavedWindowsKey(temp.StorageRoot); // the servers are ended, not asked to stop, so Windows' copy of the key stays
            run.Check(temp.Delete(), "A5 the temp folder is deleted");
        }
    }

    /// <summary>A3c (task 5.4b): the published server answers on its HTTPS port, and the certificate has the key of the library.</summary>
    private static async Task HttpsAsync(CheckRun run, ServerInfoResponse info, string storageRoot, int httpsPort, CancellationToken cancellationToken)
    {
        run.Check(info.HttpsPort == httpsPort, $"A3c server/info names the HTTPS port {httpsPort} (got {info.HttpsPort?.ToString() ?? "none"})");
        using var saved = ECDsa.Create();
        var text = await File.ReadAllTextAsync(Path.Combine(storageRoot, "data", "server-identity.key"), cancellationToken);
        saved.ImportPkcs8PrivateKey(Convert.FromBase64String(text.Trim()), out _);

        byte[] shown = [];
        using var client = new HttpClient(new HttpClientHandler
        {
            // Only this check: the certificate is self-signed, and what counts is its key, which is compared below.
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            {
                shown = certificate!.PublicKey.ExportSubjectPublicKeyInfo();
                return true;
            },
        });
        try
        {
            using var answer = await client.GetAsync($"https://127.0.0.1:{httpsPort}/api/v1/server/info", cancellationToken);
            run.Check(answer.IsSuccessStatusCode && shown.SequenceEqual(saved.ExportSubjectPublicKeyInfo()),
                "A3c HTTPS answers, and the certificate has the key of the library");
        }
        catch (HttpRequestException ex)
        {
            run.Check(false, "A3c HTTPS answers, and the certificate has the key of the library");
            run.Note(ex.Message);
        }
    }

    private static async Task<int> ConfiguredHttpsPortAsync(StorageCopy temp, CancellationToken cancellationToken)
    {
        using var config = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(temp.ConfigFile, cancellationToken));
        return config.RootElement.GetProperty("HttpsPort").GetInt32();
    }


    /// <summary>
    /// A6 (task 4.8c): the server's PATH has no FFmpeg, so only the <c>ffmpeg</c> folder next to the exe can make the picture.
    /// Makes an admin and a member on the empty library of A3, and uploads one made-up video.
    /// </summary>
    private static async Task OwnFfmpegAsync(CheckRun run, string exe, StorageCopy temp, int port, Uri address, CancellationToken cancellationToken)
    {
        var tools = FfmpegTools.FindOnPath();
        if (tools is null)
        {
            run.Check(false, "A6 ffmpeg and ffprobe are on the PATH of this computer (they make the test video)");
            return;
        }

        var exeFolder = Path.GetDirectoryName(exe)!;
        var ownFfmpeg = Path.Combine(exeFolder, "ffmpeg", "ffmpeg.exe");
        var clip = Path.Combine(temp.Folder, "4.1-clip.mp4");
        await tools.MakeClipAsync(clip, 2, 640, 360, turnedBy90: false, cancellationToken);

        // The invite of the member needs an address a phone could use; this server only listens on this computer.
        var config = System.Text.Json.Nodes.JsonNode.Parse(BuildPartAConfig(temp.StorageRoot, port, await ConfiguredHttpsPortAsync(temp, cancellationToken)))!;
        config["PairingAddresses"] = new System.Text.Json.Nodes.JsonArray("http://127.0.0.1:5999");
        await File.WriteAllTextAsync(temp.ConfigFile, config.ToJsonString(), cancellationToken);

        var path = PathWithoutFfmpeg(Environment.GetEnvironmentVariable("PATH") ?? "");
        var logFile = temp.NextLogFile();
        try
        {
            await using var server = await ExeServer.StartAsync(exe, temp.ConfigFile, exeFolder, address, logFile, cancellationToken, path);
            using var http = new HttpClient { BaseAddress = address };
            var member = DevCredentials.Create("check-member", CheckAccounts.MadeUpPassword());
            await CheckAccounts.SetUpAsync(http, member, "Check 4.1", cancellationToken);
            var api = await DevApi.LoginAsync(http, member, cancellationToken);
            await TusUpload.UploadAsync(http, clip, DateTime.UtcNow, cancellationToken);

            AssetSummary? video = null;
            var giveUpAt = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < giveUpAt && video?.Urls.Small is null)
            {
                await Task.Delay(500, cancellationToken);
                var months = await api.GetMonthsAsync(cancellationToken);
                video = months.Count == 0 ? null : (await api.GetMonthAsync(months[0], cancellationToken)).FirstOrDefault();
            }

            var picture = false;
            if (video?.Urls.Small is { } link)
            {
                using var answer = await http.GetAsync(link, cancellationToken);
                picture = answer.IsSuccessStatusCode && answer.Content.Headers.ContentType?.MediaType == "image/webp";
            }

            run.Check(picture, "A6 with no FFmpeg on the server's PATH, the uploaded video gets its picture (a WebP)");
        }
        catch (VisualCheckException ex)
        {
            run.Check(false, "A6 the published server makes the picture of a video with its own FFmpeg");
            run.Note(ex.Message);
        }

        var found = File.Exists(logFile)
            ? (await File.ReadAllLinesAsync(logFile, cancellationToken)).FirstOrDefault(line => line.Contains("FFmpeg found:", StringComparison.Ordinal))
            : null;
        run.Check(found?.Contains($"({ownFfmpeg})", StringComparison.OrdinalIgnoreCase) == true, $"A6 the log names the FFmpeg next to the exe ({ownFfmpeg})");
        run.Note(found?.Trim() ?? "The log has no \"FFmpeg found\" line.");
    }

    /// <summary>A PATH without any folder that holds an ffmpeg program.</summary>
    public static string PathWithoutFfmpeg(string path) =>
        string.Join(Path.PathSeparator, path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(entry => !File.Exists(Path.Combine(entry.Trim().Trim('"'), OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg"))));

    /// <summary>The temp config of Part A: storage folder, port, and only this computer (no firewall question for a program in artifacts).</summary>
    public static string BuildPartAConfig(string storageRoot, int port, int httpsPort) =>
        System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { ["StorageRoot"] = storageRoot, ["Port"] = port, ["HttpsPort"] = httpsPort, ["ListenOnNetwork"] = false });

    /// <summary>Opens the web app at / and waits for the wizard page with <paramref name="heading"/>. Takes a screenshot.</summary>
    internal static async Task WebAppAsync(CheckRun run, Uri address, string size, int width, int height, bool isMobile, string heading, string step, CancellationToken cancellationToken, bool fixedFolder = false)
    {
        var page = await run.NewPageAsync(width, height, isMobile);
        var name = $"{step}-{size}-setup-{(fixedFolder ? "folder-fixed" : "step1")}";
        try
        {
            var answer = await page.GotoAsync(address.AbsoluteUri);
            await page.WaitForURLAsync("**/setup", new PageWaitForURLOptions { Timeout = 60_000 });
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = heading }).WaitForAsync(new LocatorWaitForOptions { Timeout = 60_000 });
            var errorBar = await page.Locator("#blazor-error-ui").IsVisibleAsync();
            run.Check(answer?.Status == 200 && !errorBar, $"{step} [{size}] the web app loads: / goes to the wizard, \"{heading}\", no error bar");
            if (fixedFolder)
            {
                // A storage folder in the config: step 1 shows it fixed, with no folder box.
                var shown = await page.Locator("[data-testid=fixed-folder]").IsVisibleAsync() && await page.Locator("#storage-folder").CountAsync() == 0;
                run.Check(shown, $"{step} [{size}] step 1 shows the storage folder of the config file, fixed (no folder box)");
            }
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            run.Check(false, $"{step} [{size}] the web app loads and shows \"{heading}\"");
            run.Note(ex.Message.Split('\n')[0]);
        }

        await run.ScreenshotAsync(page, name + ".png");
    }

    private static IReadOnlyDictionary<string, (long Length, DateTime Written)> ListFiles(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(
                file => Path.GetRelativePath(folder, file), file => (new FileInfo(file).Length, File.GetLastWriteTimeUtc(file)), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, (long, DateTime)>();

    private static bool SameFiles(IReadOnlyDictionary<string, (long, DateTime)> before, IReadOnlyDictionary<string, (long, DateTime)> after) =>
        before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var now) && now == pair.Value);

    // ---------- Part B, started as Administrator ----------

    /// <summary>The command line that runs check 4.1-service: the same tool, the same --server and --out.</summary>
    public static (string Program, string Arguments) BuildElevatedCommand(
        string toolExe, string? toolDll, Uri server, string outputFolder, string logFile, IReadOnlyDictionary<string, string>? variables = null)
    {
        var set = string.Concat((variables ?? new Dictionary<string, string>()).Select(variable => $"set \"{variable.Key}={variable.Value}\"&& "));
        var tool = toolDll is null ? $"\"{toolExe}\"" : $"\"{toolExe}\" \"{toolDll}\"";
        var check = $"--server {server.AbsoluteUri} --check {InstalledServiceCheck.CheckName} --out \"{outputFolder}\"";
        // cmd /s /c "<command>": the outer quotes are removed and the rest runs as typed; > and 2>&1 send everything to the log file.
        return ("cmd.exe", $"/s /c \"{set}{tool} {check} > \"{logFile}\" 2>&1\"");
    }

    [SupportedOSPlatform("windows")]
    internal static async Task RunElevatedAsync(CheckRun run, string repo, IReadOnlyDictionary<string, string>? variables, CancellationToken cancellationToken)
    {
        var processPath = Environment.ProcessPath ?? throw new VisualCheckException("Cannot find this tool's own program file.");
        var dll = Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? typeof(WindowsServiceCheck).Assembly.Location
            : null;
        var logFile = Path.Combine(run.OutputFolder, "part-b.log");
        File.Delete(logFile);
        var (program, arguments) = BuildElevatedCommand(processPath, dll, run.Server, run.OutputFolder, logFile, variables);

        run.Note("Part B needs Administrator: Windows shows a UAC prompt now. Click Yes.");
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(program, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = repo,
            }) ?? throw new VisualCheckException("The Administrator part did not start.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            run.Check(false, "Part B: the UAC prompt was answered No (or closed): nothing was installed");
            return;
        }

        using (process)
        {
            var failed = 0;
            long position = 0;
            var pending = "";
            void Pump()
            {
                if (!File.Exists(logFile))
                {
                    return;
                }

                using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(position, SeekOrigin.Begin);
                using var reader = new StreamReader(stream);
                var text = pending + reader.ReadToEnd();
                position = stream.Position;
                var lines = text.Split('\n');
                pending = lines[^1];
                foreach (var line in lines[..^1].Select(line => line.TrimEnd('\r')))
                {
                    Console.WriteLine("  B| " + line);
                    if (line.StartsWith("FAIL", StringComparison.Ordinal))
                    {
                        failed++;
                    }
                }
            }

            while (!process.HasExited)
            {
                Pump();
                await Task.Delay(500, cancellationToken);
            }

            Pump();
            if (pending.Length > 0)
            {
                Console.WriteLine("  B| " + pending);
            }

            run.Check(process.ExitCode == 0 && failed == 0,
                $"Part B (as Administrator, check {InstalledServiceCheck.CheckName}): every step passed (exit code {process.ExitCode}, {failed} FAIL line(s); full text in {logFile})");
        }
    }

    /// <summary>The published exe as a plain program (not a service), with its own config file, started from another folder.</summary>
    private sealed class ExeServer : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly StreamWriter _log;

        private ExeServer(Process process, StreamWriter log, ServerInfoResponse info)
        {
            _process = process;
            _log = log;
            Info = info;
        }

        public ServerInfoResponse Info { get; }

        public static async Task<ExeServer> StartAsync(string exe, string configFile, string workingFolder, Uri address, string logFile, CancellationToken cancellationToken, string? path = null)
        {
            var startInfo = new ProcessStartInfo(exe)
            {
                WorkingDirectory = workingFolder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("--ConfigFile");
            startInfo.ArgumentList.Add(configFile);
            // Like an installed server: Production, and nothing of this developer's own settings.
            startInfo.Environment.Remove("ASPNETCORE_ENVIRONMENT");
            startInfo.Environment.Remove("DOTNET_ENVIRONMENT");
            foreach (var name in startInfo.Environment.Keys.Where(key => key.StartsWith("PHOTOLIBRARY_", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                startInfo.Environment.Remove(name);
            }

            if (path is not null)
            {
                startInfo.Environment["PATH"] = path;
            }

            var log = new StreamWriter(logFile, append: false) { AutoFlush = true };
            var process = new Process { StartInfo = startInfo };
            process.OutputDataReceived += (_, e) => Write(log, e.Data);
            process.ErrorDataReceived += (_, e) => Write(log, e.Data);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var giveUpAt = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < giveUpAt)
            {
                if (process.HasExited)
                {
                    var exitCode = process.ExitCode;
                    await StopAsync(process, log);
                    throw new VisualCheckException($"The published server stopped at once (exit code {exitCode}). {LastLines(logFile)}");
                }

                try
                {
                    if (await http.GetFromJsonAsync<ServerInfoResponse>(new Uri(address, "api/v1/server/info"), cancellationToken) is { } info)
                    {
                        return new ExeServer(process, log, info);
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    // Not up yet.
                }

                await Task.Delay(250, cancellationToken);
            }

            await StopAsync(process, log);
            throw new VisualCheckException($"The published server did not answer within 90 seconds. {LastLines(logFile)}");
        }

        private static string LastLines(string logFile)
        {
            try
            {
                using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                var lines = reader.ReadToEnd().Split('\n').Select(line => line.Trim()).Where(line => line.Contains("FTL]", StringComparison.Ordinal) || line.Contains("Exception:", StringComparison.Ordinal));
                return "Log: " + string.Join(" | ", lines.Take(2));
            }
            catch (IOException)
            {
                return "";
            }
        }

        private static void Write(StreamWriter log, string? line)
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
                    // Stopped.
                }
            }
        }

        private static async Task StopAsync(Process process, StreamWriter log)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await process.WaitForExitAsync(wait.Token);
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
            {
                // Already gone.
            }

            lock (log)
            {
                log.Dispose();
            }

            process.Dispose();
        }

        public async ValueTask DisposeAsync() => await StopAsync(_process, _log);
    }
}
