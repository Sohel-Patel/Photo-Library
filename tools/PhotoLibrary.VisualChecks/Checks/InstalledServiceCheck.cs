using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.1d, check 4.1 Part B: the REAL installer on this PC, as Administrator. Started by check 4.1 (after the owner clicked Yes on the
/// UAC prompt) as check "4.1-service"; never run it by hand. It refuses to start next to a real installation (service, program folder,
/// firewall rule, config file, or something on the port).
/// <list type="number">
/// <item>B1 silent install with <c>/PORT=5092</c> (never the dev server's 5080);</item>
/// <item>B2 to B7: the service is Automatic (Delayed Start), runs as NT SERVICE\PhotoLibrary, recovery 5 s / 60 s / 60 s with the failure flag,
/// the Event Log source, the firewall rule (Private only, TCP 5092, the installed exe), the config file and its folder rights, the start-up log;</item>
/// <item>B8 the web app answers on 5092; B9 a normal stop is NOT a failure (no restart), start again;</item>
/// <item>B10 the setup wizard's storage step: the service stops with exit code 3 and the service manager starts it again by itself, the wizard goes on
/// (the library is a temp folder in the check folder);</item>
/// <item>B10b (task 4.8d) a member uploads an H.264 MP4, an HEVC MOV and a photo: the service makes their pictures with the installed FFmpeg;</item>
/// <item>B10c (task 4.9c) the installed service announces itself on the home network, says goodbye at <c>sc stop</c>, and its key file is closed
/// even for this Administrator check;</item>
/// <item>B10d (task 5.4h) encrypted connections on port 5093 work under the service's own account, with the server's key;</item>
/// <item>B11 a forced kill: the service comes back by itself (the second failure in the hour: after 60 s);</item>
/// <item>B12 the "ffmpeg" folder is removed (an install like 0.2.1) and two new videos stay waiting; then upgrade (the installer again, WITHOUT
/// /PORT): config, port and library kept, and the waiting videos get their pictures;</item>
/// <item>B12r (task 4.10e) the Start menu entry "PhotoLibrary  Reset the admin password" points at the installed program with <c>reset-admin-password</c>; the
/// installed reset refuses a password from a pipe even as Administrator (the typed reset is the owner's hand step); B13r the uninstall removes the entry;</item>
/// <item>B13 uninstall: service, rule, Event Log source, "Installed apps" entry and FFmpeg gone; config, originals and thumbnails kept; the
/// firewall rule for finding the server is gone too, and the service's Windows profile is gone or marked for the next restart (task 4.9c);</item>
/// <item>B15a, B15 (task 5.4h) the real installer of 0.4.1, then of 0.5.0, and each time the new one over it: the config byte for byte the same, both ports open, HTTPS works;
/// B16 a library copied with the README's command keeps its key; B17 uninstall.</item>
/// </list>
/// Next to an installed server it runs only with the one-run switch: see <see cref="InstalledServerKeeper"/> (steps B0a and B18).
/// At the end everything is put back as it was (also after a failure): uninstall, temp library deleted, %ProgramData%\PhotoLibrary deleted only if
/// it did not exist before, an Event Log source that existed before is put back; then the PC is compared with the state before the check.
/// </summary>
public sealed partial class InstalledServiceCheck : IVisualCheck
{
    public const string CheckName = "4.1-service";

    /// <summary>The port of the test installation: never the dev server's 5080, and not 5091 (the wizard checks' temp server).</summary>
    public const int Port = 5092;

    private const string AdminUser = "admin";
    private const string AdminPassword = "service check password";
    private const string ServerName = "Service check";

    public string Name => CheckName;

    public string Description => "Part B of check 4.1 (started by check 4.1 as Administrator; do not run it by hand)";

    public bool NeedsLogin => false;

    public bool RunsInsideAnotherCheck => true;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new VisualCheckException("Part B of check 4.1 runs only on Windows.");
        }

        await RunPartBAsync(run, TempServer.FindRepoRoot(AppContext.BaseDirectory), cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    public static async Task RunPartBAsync(CheckRun run, string repo, CancellationToken cancellationToken)
    {
        if (!WindowsMachine.IsAdministrator())
        {
            throw new VisualCheckException("Part B of check 4.1 must run as Administrator (check 4.1 starts it after the UAC prompt).");
        }

        if (Environment.GetEnvironmentVariable(InstalledServerKeeper.RestoreOnlyVariable) == "1")
        {
            await InstalledServerKeeper.PutBackAsync(run);
            return;
        }

        if (InstalledServerKeeper.IsAside)
        {
            run.Check(false, $"B0 an earlier run did not put the installed server back: run --check {InstalledServerKeeper.RestoreCheckName} first");
            return;
        }

        var version = ReleaseFiles.ReadVersion(repo);
        var installer = ReleaseFiles.Installer(repo, version);
        if (!File.Exists(installer) || !ReleaseFiles.HasVersion(installer, version))
        {
            run.Check(false, $"B0 the installer {installer} exists and is version {version}: run deploy\\windows\\build-installer.ps1 -Publish first");
            return;
        }

        // The default next to an installed server is to refuse (the reasons below). Only the owner's switch of today puts that server aside.
        if (!WindowsMachine.ServiceExists() || !InstalledServerKeeper.IsAllowedNow())
        {
            await RunOnCleanPcAsync(run, installer, version, installedServerIsAside: false, cancellationToken);
            return;
        }

        try
        {
            if (await InstalledServerKeeper.PutAsideAsync(run, [Port, HttpsPort, DefaultHttpsPort], cancellationToken))
            {
                await RunOnCleanPcAsync(run, installer, version, installedServerIsAside: true, cancellationToken);
            }
        }
        finally
        {
            if (InstalledServerKeeper.IsAside)
            {
                await InstalledServerKeeper.PutBackAsync(run);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task RunOnCleanPcAsync(CheckRun run, string installer, string version, bool installedServerIsAside, CancellationToken cancellationToken)
    {
        var before = WindowsMachine.ReadState(Port);
        var reasons = before.ReasonsNotToStart(Port, installedServerIsAside)
            .Concat(new[] { HttpsPort, DefaultHttpsPort }.Where(WindowsMachine.PortAnswers).Select(port => $"something already answers on port {port}")).ToList();
        if (reasons.Count > 0)
        {
            run.Check(false, "B0 this PC has no PhotoLibrary installation (Part B never works next to a real one): " + string.Join("; ", reasons));
            return;
        }

        run.Check(true, $"B0 no PhotoLibrary service, program folder, firewall rule, config file or \"Installed apps\" entry; port {Port} is free");
        var savedSource = WindowsMachine.SaveEventSource();
        if (savedSource is not null)
        {
            run.Note("the Event Log source PhotoLibrary ALREADY exists before the check (left from earlier work): it is saved and put back as it was at the end");
        }

        var dataFolderExisted = Directory.Exists(InstalledNames.DataFolder);
        var dataFilesBefore = dataFolderExisted
            ? Directory.GetFiles(InstalledNames.DataFolder, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        run.Note($@"{InstalledNames.DataFolder} {(dataFolderExisted ? "exists before the check: only the files the check adds are deleted at the end" : "does not exist before the check: it is deleted at the end")}");

        if (WindowsMachine.ServiceProfileExists())
        {
            run.Note($"{InstalledNames.ProfileFolder} ALREADY exists before the check (left from an earlier installation): the uninstall in B13 removes it");
        }

        StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        var temp = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck41);
        var serviceFolder = Path.Combine(temp.Folder, "service");
        Directory.CreateDirectory(serviceFolder);
        var library = Path.Combine(serviceFolder, "library");
        run.Note($"temp library folder (made by the wizard): {library}");

        var part = new PartB(run, installer, version, temp.Folder, library, cancellationToken);
        try
        {
            await part.RunStepsAsync();
        }
        catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException or IOException or InvalidOperationException)
        {
            run.Check(false, "Part B stopped early: " + ex.Message.Split('\n')[0]);
        }
        finally
        {
            await CleanUpAsync(run, part, savedSource, dataFolderExisted, dataFilesBefore, temp);
        }

        var after = WindowsMachine.ReadState(Port);
        var differences = MachineState.Differences(before, after);
        run.Check(differences.Count == 0, "B14 the PC is as before the check (service, program folder, firewall rule, Event Log source, ProgramData, \"Installed apps\", port)");
        foreach (var line in differences)
        {
            run.Note(line);
        }

        run.CheckBrowserErrors();
    }

    /// <summary>Puts the PC back, whatever happened. Each part is tried on its own, so one failure does not leave the rest.</summary>
    [SupportedOSPlatform("windows")]
    private static async Task CleanUpAsync(
        CheckRun run, PartB part, IReadOnlyList<(string, Microsoft.Win32.RegistryValueKind, object)>? savedSource,
        bool dataFolderExisted, HashSet<string> dataFilesBefore, StorageCopy temp)
    {
        var cancel = CancellationToken.None;
        if (WindowsMachine.UninstallEntryExists() && File.Exists(InstalledProgram.Uninstaller))
        {
            run.Note("clean-up: the uninstaller runs (a step above failed before B13)");
            await part.UninstallAsync();
        }

        if (WindowsMachine.ServiceExists())
        {
            run.Note("clean-up: the service is still there: stop + delete");
            await WindowsMachine.RunAsync("sc.exe", ["stop", InstalledNames.ServiceName], cancel);
            await Task.Delay(TimeSpan.FromSeconds(5), cancel);
            await WindowsMachine.RunAsync("sc.exe", ["delete", InstalledNames.ServiceName], cancel);
        }

        if (WindowsMachine.ReadFirewallRules().Count > 0)
        {
            run.Note("clean-up: the firewall rule is still there: deleted");
            await WindowsMachine.RunAsync("netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={InstalledNames.FirewallRule}"], cancel);
        }

        if (WindowsMachine.ReadFirewallRules(InstalledNames.DiscoveryRule).Count > 0)
        {
            run.Note("clean-up: the firewall rule for finding the server is still there: deleted");
            await WindowsMachine.RunAsync("netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={InstalledNames.DiscoveryRule}"], cancel);
        }

        WindowsMachine.RestoreEventSource(savedSource);

        if (Directory.Exists(InstalledNames.ProgramFolder))
        {
            run.Note($"clean-up: {InstalledNames.ProgramFolder} is still there: deleted");
            TryDelete(() => Directory.Delete(InstalledNames.ProgramFolder, recursive: true));
        }

        // Keep the start-up log with the screenshots before the folder goes.
        var startupLogs = Path.Combine(InstalledNames.DataFolder, "logs");
        if (Directory.Exists(startupLogs))
        {
            foreach (var log in Directory.GetFiles(startupLogs, "*.log"))
            {
                TryDelete(() => File.Copy(log, Path.Combine(run.OutputFolder, "service-" + Path.GetFileName(log)), overwrite: true));
            }
        }

        if (!dataFolderExisted)
        {
            TryDelete(() => Directory.Delete(InstalledNames.DataFolder, recursive: true));
        }
        else
        {
            foreach (var file in Directory.GetFiles(InstalledNames.DataFolder, "*", SearchOption.AllDirectories).Where(file => !dataFilesBefore.Contains(file)))
            {
                TryDelete(() => File.Delete(file));
            }
        }

        // Keep the setup logs with the screenshots, then delete the temp folder (library included).
        foreach (var log in Directory.GetFiles(temp.Folder, "*.log"))
        {
            File.Copy(log, Path.Combine(run.OutputFolder, Path.GetFileName(log)), overwrite: true);
        }

        run.Check(temp.Delete(), "B14 the temp library folder is deleted");
        run.Check(dataFolderExisted || !Directory.Exists(InstalledNames.DataFolder),
            $@"B14 {InstalledNames.DataFolder} is deleted (it did not exist before the check)");
    }

    private static void TryDelete(Action delete)
    {
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                delete();
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(500);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return; // B14 reports what is left
            }
        }
    }

    /// <summary>The steps B1 to B13, in order. A step that cannot go on throws; the clean-up runs anyway.</summary>
    [SupportedOSPlatform("windows")]
    private sealed partial class PartB(CheckRun run, string installer, string version, string tempFolder, string library, CancellationToken cancellationToken)
    {
        private static readonly Uri Address = new($"http://localhost:{Port}/");


        private readonly HttpClient _http = new() { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(5) };

        public async Task RunStepsAsync()
        {
            // ---------- B1 install ----------
            _keyFilesBefore = KeyCopies(InstalledNames.ProfileFolder);
            var watch = Stopwatch.StartNew();
            var (code, log) = await RunInstallerAsync("install", $"/PORT={Port}", $"/HTTPSPORT={HttpsPort}");
            run.Check(code == 0, $"B1 silent install with /PORT={Port} /HTTPSPORT={HttpsPort}: exit code 0 (got {code}, {watch.Elapsed.TotalSeconds:0} s)");
            run.Check(!log.Contains("some steps did not work", StringComparison.Ordinal), "B1 the setup log has no \"some steps did not work\" message");
            if (code != 0 || !WindowsMachine.ServiceExists())
            {
                throw new VisualCheckException("the installer did not install the service; see install.log in the screenshot folder");
            }

            CheckServiceSettings("B2");
            var status = await WaitForRunningAsync(TimeSpan.FromSeconds(60));
            run.Check(status.State == ServiceStatus.Running, $"B3 the service is running ({status})");
            var owner = await WindowsMachine.ProcessOwnerAsync(status.ProcessId, cancellationToken);
            run.Check(string.Equals(owner, InstalledNames.ServiceAccount, StringComparison.OrdinalIgnoreCase),
                $"B3 its process really runs as {InstalledNames.ServiceAccount} (got '{owner}')");

            // ---------- B4 to B7 ----------
            run.Check(WindowsMachine.EventSourceExists(), "B4 the Event Log source PhotoLibrary exists (Application log)");
            CheckFirewall("B5");
            var config = ReadConfig();
            run.Check(config.Port == Port && string.IsNullOrEmpty(config.StorageRoot),
                $"B6 {InstalledNames.ConfigFile} has \"Port\": {Port} and no storage folder yet (got port {config.Port?.ToString() ?? "none"})");
            run.Check(WindowsMachine.FolderGrantsModify(InstalledNames.DataFolder, WindowsMachine.ServiceSid(InstalledNames.ServiceName)),
                $@"B6 {InstalledNames.ServiceAccount} has Modify rights on {InstalledNames.DataFolder} (config file + start-up log)");
            var startupLog = ReadStartupLog();
            var serviceLine = startupLog.Contains("Windows service: true", StringComparison.OrdinalIgnoreCase); // the file writes "true", the console "True"
            run.Check(serviceLine, $@"B7 the start-up log in {InstalledNames.DataFolder}\logs says the server runs as a Windows service");
            if (!serviceLine)
            {
                foreach (var line in startupLog.Split('\n').Where(line => line.Trim().Length > 0).Take(6))
                {
                    run.Note("start-up log: " + line.Trim());
                }
            }

            // ---------- B8 the web app ----------
            var info = await WaitForInfoAsync(TimeSpan.FromSeconds(60));
            run.Check(info is { StorageReady: false, SetupDone: false } && info.Version == version,
                $"B8 server/info on port {Port}: version {version}, setup mode (got {info?.Version ?? "no answer"})");
            await WindowsServiceCheck.WebAppAsync(run, Address, "desktop", 1280, 800, false, "Where should your photos be kept?", "B8", cancellationToken);

            // ---------- B9 a normal stop is not a failure ----------
            await WindowsMachine.RunAsync("sc.exe", ["stop", InstalledNames.ServiceName], cancellationToken);
            status = await WaitForStateAsync(ServiceStatus.Stopped, TimeSpan.FromSeconds(30));
            run.Check(status.State == ServiceStatus.Stopped && status.ExitCode == 0, $"B9 sc stop: the service stops cleanly, exit code 0 ({status})");
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            status = await WindowsMachine.QueryServiceAsync(cancellationToken);
            run.Check(status.State == ServiceStatus.Stopped, $"B9 10 s later it is still stopped: a normal stop does not start the recovery ({status})");
            await WindowsMachine.RunAsync("sc.exe", ["start", InstalledNames.ServiceName], cancellationToken);
            status = await WaitForRunningAsync(TimeSpan.FromSeconds(60));
            info = await WaitForInfoAsync(TimeSpan.FromSeconds(60));
            run.Check(status.State == ServiceStatus.Running && info is not null, $"B9 sc start: running and answering again ({status})");

            // ---------- B10 the wizard's storage step = a service restart ----------
            await WizardAsync(status.ProcessId);

            // ---------- B10b videos on the new install ----------
            await NewInstallVideosAsync();

            // ---------- B10c the service on the home network ----------
            await AnnouncementAsync();

            // ---------- B10d encrypted connections under the service's own account ----------
            await HttpsStepAsync();

            // ---------- B11 a forced kill ----------
            await KillAsync();

            CheckKeyCopies("B11", 1, "after the kill (the next start overwrote it)");

            // ---------- B12 upgrade, over an installation without FFmpeg ----------
            await UpgradeAsync();

            // ---------- B12r the Start menu entry of the admin password reset (task 4.10e) ----------
            await ResetEntryAsync();

            // ---------- B13 uninstall ----------
            await UninstallStepAsync();
            ResetEntryGone();

            // ---------- B15a, B15, B16 updates from versions without HTTPS, and a copied library ----------
            await UpdatesFromBeforeHttpsAsync();
            run.Check(await UninstallAsync(), "B17 silent uninstall finished");
        }

        private void CheckServiceSettings(string step)
        {
            var settings = WindowsMachine.ReadServiceSettings();
            if (settings is null)
            {
                run.Check(false, $"{step} the service settings can be read");
                return;
            }

            run.Check(settings.StartType == 2 && settings.DelayedAutoStart, $"{step} start type Automatic (Delayed Start) (Start={settings.StartType}, delayed={settings.DelayedAutoStart})");
            run.Check(string.Equals(settings.Account, InstalledNames.ServiceAccount, StringComparison.OrdinalIgnoreCase),
                $"{step} the service account is {InstalledNames.ServiceAccount} (got '{settings.Account}')");
            run.Check(string.Equals(settings.ImagePath.Trim('"'), InstalledNames.ProgramExe, StringComparison.OrdinalIgnoreCase) && settings.ImagePath.StartsWith('"'),
                $"{step} the program is \"{InstalledNames.ProgramExe}\" (in quotes: the path has a space) (got {settings.ImagePath})");
            run.Check(settings.SidType == 1, $"{step} the service SID type is unrestricted (got {settings.SidType})");
            var recovery = settings.Recovery;
            var expected = new[] { (FailureActions.RestartAction, 5000), (FailureActions.RestartAction, 60000), (FailureActions.RestartAction, 60000) };
            run.Check(recovery is not null && recovery.ResetSeconds == 3600 && recovery.Actions.SequenceEqual(expected),
                $"{step} recovery: restart after 5 s, then 60 s, then 60 s; the count resets after 1 hour (got {recovery?.ToString() ?? "none"})");
            run.Check(settings.FailureFlag, $"{step} the failure flag is on (a stop with an error code counts as a failure)");
        }

        private void CheckFirewall(string step, int httpsPort = HttpsPort)
        {
            var rules = WindowsMachine.ReadFirewallRules();
            run.Check(rules.Count == 1 && rules[0].IsPrivateOnlyRuleFor(Port, InstalledNames.ProgramExe, httpsPort),
                $"{step} ONE firewall rule PhotoLibrary: on, inbound, allow, Private ONLY, TCP {Port} and {httpsPort}, the installed exe ({string.Join(" | ", rules)})");
            var discovery = WindowsMachine.ReadFirewallRules(InstalledNames.DiscoveryRule);
            run.Check(discovery.Count == 1 && discovery[0].IsDiscoveryRuleFor(InstalledNames.ProgramExe),
                $"{step} ONE firewall rule {InstalledNames.DiscoveryRule}: on, inbound, allow, Private ONLY, UDP 5353, LOCAL SUBNET only, the installed exe ({string.Join(" | ", discovery)})");
        }

        private async Task WizardAsync(int pidBefore)
        {
            // The service account may write the temp folder (a real library folder on a data drive gets this from the drive's own rights).
            var serviceFolder = Path.GetDirectoryName(library)!;
            var (grant, _) = await WindowsMachine.RunAsync("icacls.exe", [serviceFolder, "/grant", $"{InstalledNames.ServiceAccount}:(OI)(CI)M"], cancellationToken);
            run.Check(grant == 0, $"B10 {InstalledNames.ServiceAccount} may write the temp library's parent folder");

            var page = await run.NewPageAsync(1280, 800);
            await page.GotoAsync(Address.AbsoluteUri);
            await page.WaitForURLAsync("**/setup", new PageWaitForURLOptions { Timeout = 60_000 });
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Where should your photos be kept?" }).WaitForAsync(new LocatorWaitForOptions { Timeout = 60_000 });
            await page.GetByLabel("Folder", new PageGetByLabelOptions { Exact = true }).FillAsync(library);
            await Button(page, "Check this folder").ClickAsync();
            await page.Locator("[data-testid=folder-report]").WaitForAsync();
            await run.ScreenshotAsync(page, "B10-storage-folder.png");
            if (await page.Locator("#confirm-warnings").CountAsync() > 0)
            {
                run.Note("the folder gets a warning: \"Use this folder anyway\" is ticked");
                await page.GetByLabel("Use this folder anyway").CheckAsync();
            }

            // Watch the service while the wizard restarts it: every state with its exit code and process id.
            using var watching = new CancellationTokenSource();
            var seen = new List<(TimeSpan At, ServiceStatus Status)>();
            var clock = Stopwatch.StartNew();
            var watcher = Task.Run(async () =>
            {
                ServiceStatus? last = null;
                while (!watching.IsCancellationRequested)
                {
                    var now = await WindowsMachine.QueryServiceAsync(CancellationToken.None);
                    if (now != last)
                    {
                        lock (seen)
                        {
                            seen.Add((clock.Elapsed, now));
                        }

                        last = now;
                    }

                    await Task.Delay(150, CancellationToken.None);
                }
            }, CancellationToken.None);

            await Button(page, "Use this folder").ClickAsync();
            var wizardWentOn = true;
            try
            {
                await page.Locator("[data-testid=step-counter]").Filter(new LocatorFilterOptions { HasText = "Step 2 of 5" })
                    .WaitForAsync(new LocatorWaitForOptions { Timeout = 90_000 });
                await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Create the admin account" }).WaitForAsync();
            }
            catch (TimeoutException)
            {
                wizardWentOn = false;
            }

            var wizardTime = clock.Elapsed;
            await Task.Delay(1000, cancellationToken);
            await watching.CancelAsync();
            await watcher;
            await run.ScreenshotAsync(page, "B10-wizard-after-restart.png");

            List<(TimeSpan At, ServiceStatus Status)> states;
            lock (seen)
            {
                states = [.. seen];
            }

            foreach (var (at, state) in states)
            {
                run.Note($"{at.TotalSeconds,5:0.0} s  {state}");
            }

            var stoppedWith3 = states.FirstOrDefault(s => s.Status.State == ServiceStatus.Stopped);
            var runningAgain = states.LastOrDefault(s => s.Status.State == ServiceStatus.Running && s.Status.ProcessId != pidBefore && s.Status.ProcessId != 0);
            run.Check(stoppedWith3.Status is { ExitCode: 3 }, $"B10 after the storage step the service stops with exit code 3 (got {stoppedWith3.Status?.ToString() ?? "no stop seen"})");
            run.Check(runningAgain.Status is not null && runningAgain.At > stoppedWith3.At,
                $"B10 the service manager starts it again by itself with a new process ({(runningAgain.Status is null ? "not seen" : $"after {(runningAgain.At - stoppedWith3.At).TotalSeconds:0.0} s stopped; the recovery waits 5 s")})");
            run.Check(wizardWentOn, $"B10 the wizard goes on by itself: step 2 of 5, \"Create the admin account\" ({wizardTime.TotalSeconds:0} s after the click)");
            var config = ReadConfig();
            run.Check(string.Equals(config.StorageRoot, library, StringComparison.OrdinalIgnoreCase) && config.Port == Port,
                $"B10 the config file has the chosen folder and still port {Port}");
            run.Check(File.Exists(Path.Combine(library, "data", "library.db")), "B10 the new library's database is in the chosen folder");
            run.Check(ReadStartupLog().Contains("the service manager starts it again", StringComparison.Ordinal),
                "B10 the start-up log says the server stopped so the service manager starts it again");
            if (!wizardWentOn)
            {
                throw new VisualCheckException("the wizard did not go on after the service restart");
            }

            // The rest of the wizard, so the upgrade has a real library with an account.
            await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync(AdminUser);
            await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(AdminPassword);
            await page.GetByLabel("Password again").FillAsync(AdminPassword);
            await Button(page, "Next").ClickAsync();
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "How much space may it use?" }).WaitForAsync();
            await Button(page, "Next").ClickAsync();
            await page.GetByLabel("Server name").FillAsync(ServerName);
            await Button(page, "Finish").ClickAsync();
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = $"{ServerName} is ready" }).WaitForAsync(new LocatorWaitForOptions { Timeout = 60_000 });
            await run.ScreenshotAsync(page, "B10-wizard-done.png");
            var info = await WaitForInfoAsync(TimeSpan.FromSeconds(10));
            run.Check(info is { SetupDone: true, ServerName: ServerName }, $"B10 the wizard finished: setup done, server name \"{ServerName}\"");
        }

        private async Task KillAsync()
        {
            var status = await WindowsMachine.QueryServiceAsync(cancellationToken);
            var (code, _) = await WindowsMachine.RunAsync("taskkill.exe", ["/F", "/PID", status.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)], cancellationToken);
            var clock = Stopwatch.StartNew();
            run.Check(code == 0, $"B11 the server process {status.ProcessId} is killed (taskkill /F)");
            // The wizard's stop was the first failure of the hour, so this is the second: the recovery waits 60 s.
            var back = await WaitForAsync(s => s.State == ServiceStatus.Running && s.ProcessId != status.ProcessId && s.ProcessId != 0, TimeSpan.FromSeconds(100));
            var info = back.State == ServiceStatus.Running ? await WaitForInfoAsync(TimeSpan.FromSeconds(60)) : null;
            run.Check(back.State == ServiceStatus.Running && info is { SetupDone: true },
                $"B11 it comes back by itself and answers ({clock.Elapsed.TotalSeconds:0} s; second failure within the hour = the 60 s recovery action)");
        }

        private async Task UpgradeAsync()
        {
            await RemoveFfmpegAndUploadAsync();
            var logLinesBefore = LibraryLog().Count;
            var configBefore = await File.ReadAllBytesAsync(InstalledNames.ConfigFile, cancellationToken);
            var pidBefore = (await WindowsMachine.QueryServiceAsync(cancellationToken)).ProcessId;
            var (code, log) = await RunInstallerAsync("upgrade"); // no /PORT: the port must come from the config file
            run.Check(code == 0 && !log.Contains("some steps did not work", StringComparison.Ordinal), $"B12 upgrade (the installer again, without /PORT): exit code 0 (got {code})");
            var configAfter = await File.ReadAllBytesAsync(InstalledNames.ConfigFile, cancellationToken);
            run.Check(configBefore.AsSpan().SequenceEqual(configAfter), "B12 the config file is exactly the same");
            var status = await WaitForRunningAsync(TimeSpan.FromSeconds(60));
            var info = await WaitForInfoAsync(TimeSpan.FromSeconds(60));
            run.Check(status.State == ServiceStatus.Running && status.ProcessId != pidBefore, $"B12 the service was restarted and runs ({status})");
            run.Check(info is { SetupDone: true, StorageReady: true, ServerName: ServerName },
                $"B12 it answers on port {Port} with the same library (setup done, server name \"{ServerName}\")");
            CheckServiceSettings("B12");
            CheckFirewall("B12");
            using var login = await _http.PostAsJsonAsync("api/v1/auth/login",
                new LoginRequest { UserName = AdminUser, Password = AdminPassword, DeviceName = "Check 4.1" }, cancellationToken);
            run.Check(login.IsSuccessStatusCode, $"B12 the admin account still logs in ({(int)login.StatusCode})");
            await CheckHttpsAsync("B12", HttpsPort, _key);
            await CheckRepairedAsync(logLinesBefore);
        }

        private async Task UninstallStepAsync()
        {
            var originals = Fingerprints(Path.Combine(library, "library"));
            var thumbs = Fingerprints(Path.Combine(library, "thumbs"));
            var clock = Stopwatch.StartNew();
            var gone = await UninstallAsync();
            run.Check(gone, $"B13 silent uninstall finished ({clock.Elapsed.TotalSeconds:0} s)");
            run.Check(!WindowsMachine.ServiceExists(), "B13 the service is gone");
            run.Check(WindowsMachine.ReadFirewallRules().Count == 0, "B13 the firewall rule is gone");
            run.Check(WindowsMachine.ReadFirewallRules(InstalledNames.DiscoveryRule).Count == 0, "B13 the firewall rule for finding the server is gone");
            await CheckProfileGoneAsync();
            run.Check(!WindowsMachine.EventSourceExists(), "B13 the Event Log source is gone");
            run.Check(!WindowsMachine.UninstallEntryExists(), "B13 the \"Installed apps\" entry is gone");
            run.Check(!Directory.Exists(InstalledNames.ProgramFolder), $"B13 {InstalledNames.ProgramFolder} is gone");
            run.Check(!WindowsMachine.PortAnswers(Port), $"B13 nothing answers on port {Port}");
            CheckKeptAfterUninstall(originals, thumbs);
            var config = ReadConfig();
            run.Check(config.Port == Port && string.Equals(config.StorageRoot, library, StringComparison.OrdinalIgnoreCase),
                "B13 the config file is KEPT (port and library folder still in it)");
            run.Check(File.Exists(Path.Combine(library, "data", "library.db")), "B13 the library is KEPT (its database is still there)");
            run.Check(!WindowsMachine.FolderNamesAccount(InstalledNames.DataFolder, WindowsMachine.ServiceSid(InstalledNames.ServiceName)),
                $@"B13 {InstalledNames.DataFolder} no longer gives rights to {InstalledNames.ServiceAccount}");
        }

        public Task<bool> UninstallAsync() => InstalledProgram.UninstallAsync(Path.Combine(tempFolder, "uninstall.log"));

        private async Task<(int Code, string Log)> RunInstallerAsync(string name, params string[] ports)
        {
            var logFile = Path.Combine(tempFolder, $"{name}.log");
            var code = await InstalledProgram.InstallAsync(installer, logFile, ports, cancellationToken);
            return (code, File.Exists(logFile) ? await File.ReadAllTextAsync(logFile, cancellationToken) : "");
        }

        private Task<ServiceStatus> WaitForRunningAsync(TimeSpan limit) => WaitForStateAsync(ServiceStatus.Running, limit);

        private Task<ServiceStatus> WaitForStateAsync(int state, TimeSpan limit) => WaitForAsync(s => s.State == state, limit);

        private async Task<ServiceStatus> WaitForAsync(Func<ServiceStatus, bool> wanted, TimeSpan limit)
        {
            var giveUpAt = DateTime.UtcNow + limit;
            while (true)
            {
                var status = await WindowsMachine.QueryServiceAsync(cancellationToken);
                if (wanted(status) || DateTime.UtcNow > giveUpAt)
                {
                    return status;
                }

                await Task.Delay(250, cancellationToken);
            }
        }

        private async Task<ServerInfoResponse?> WaitForInfoAsync(TimeSpan limit)
        {
            var giveUpAt = DateTime.UtcNow + limit;
            while (DateTime.UtcNow < giveUpAt)
            {
                try
                {
                    if (await _http.GetFromJsonAsync<ServerInfoResponse>("api/v1/server/info", cancellationToken) is { } info)
                    {
                        return info;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    // Not up yet.
                }

                await Task.Delay(500, cancellationToken);
            }

            return null;
        }

        private static (int? Port, string? StorageRoot) ReadConfig()
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(InstalledNames.ConfigFile));
                int? port = json.RootElement.TryGetProperty("Port", out var p) && p.TryGetInt32(out var number) ? number : null;
                var root = json.RootElement.TryGetProperty("StorageRoot", out var r) ? r.GetString() : null;
                return (port, root);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return (null, null);
            }
        }

        private static string ReadStartupLog()
        {
            var folder = Path.Combine(InstalledNames.DataFolder, "logs");
            if (!Directory.Exists(folder))
            {
                return "";
            }

            return string.Join("\n", Directory.GetFiles(folder, "startup-*.log").Select(file =>
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }));
        }

        private static ILocator Button(IPage page, string name) =>
            page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = name, Exact = true });
    }
}
