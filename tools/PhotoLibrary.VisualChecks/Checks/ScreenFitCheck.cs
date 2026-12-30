using System.Globalization;
using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.Rb: "the app works on every screen". It pretends to be other phones (size, density, text size, turned on its side, other camera
/// shapes and navigation styles), opens every screen of the app on each, and checks the page's boxes and the screenshot against the rules
/// R1 to R7 (see <c>docs/tasks/3.R-every-screen.md</c>). It only REPORTS: the problems are written to <c>report.md</c>; the app is not
/// changed. With <c>PL_CHECK_3R_REPORT_ONLY=1</c> the problems are not failures (the first run, task 3.Rb); without it, every problem is a failed step.
/// <para>
/// Setup like check 3.4: its own small NEW library on a <see cref="CopyServer"/> (a temp folder, prefix <c>3.R-</c>; <c>.devdata</c> is never
/// opened), a second small server for the question "Connect to a different server?", and <c>adb reverse</c> links. The emulator runs the whole
/// list of pretend phones; a real phone the short one, and only the ones it lets adb make (the Oppo / ColorOS refuses <c>wm size</c>, <c>wm density</c>
/// and the text size: it runs its own screen upright and on its side, and the report says what was skipped).
/// </para>
/// <para>
/// THE DEVICE IS ALWAYS PUT BACK. Before the first change the check writes the screen size, density, text size, rotation, camera and
/// navigation switches, Do Not Disturb and "stay awake" to a file (<see cref="DeviceStateTool"/>). They are restored in a <c>finally</c> (also
/// after Ctrl+C), read again, compared, and a difference FAILS loudly. If the check was killed, the next run (or <c>--check 3.R-restore</c>)
/// puts the device back first.
/// </para>
/// </summary>
public sealed partial class ScreenFitCheck : IVisualCheck
{
    private const string ServerName = "Screen PC";
    private const string OtherServerName = "Other PC";
    private const string KeepFolder = "pl_keep";

    public string Name => "3.R";

    public string Description =>
        "The Android app on every screen size: pretend phones (size, density, text size, sideways, camera, navigation), every screen, rules R1-R7, report.md";

    public bool NeedsLogin => false;

    private CheckRun _run = null!;
    private Adb _adb = null!;
    private PhoneApp _app = null!;
    private PhoneDriver _d = null!;
    private DevCredentials _credentials = null!;
    private CancellationToken _token;
    private string _repoRoot = "";
    private string _deviceName = "";
    private string _androidVersion = "";
    private string _webViewVersion = "";
    private bool _isEmulator;
    private bool _reportOnly;
    private DeviceState _baseline = null!;
    private DeviceState _working = null!;
    private DeviceStateTool _tool = null!;
    private ScreenFitReport _report = null!;
    private ScreenFitLibrary? _library;
    private StorageCopy? _copyB;
    private CopyServer? _serverB;
    private int _phonePortA;
    private int _phonePortB;
    private int _stepNumber;
    private int _stepCount;
    private IReadOnlyCollection<string>? _downloadsAtStart;
    private System.Diagnostics.Stopwatch _runClock = new();

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out var credentials, out var credentialsError))
        {
            throw new VisualCheckException(credentialsError);
        }

        _run = run;
        _credentials = credentials!;
        _token = cancellationToken;
        _repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        _reportOnly = Environment.GetEnvironmentVariable("PL_CHECK_3R_REPORT_ONLY") == "1";
        _report = new ScreenFitReport("Check 3.R: the app on every screen");
        _onlyKeyBox = Environment.GetEnvironmentVariable("PL_CHECK_3R_ONLY_KEY_BOX") == "1";
        if (_onlyKeyBox)
        {
            run.Note("NOT a full run: only the message \"Your server's security key has changed\" is measured (PL_CHECK_3R_ONLY_KEY_BOX)");
        }


        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        var androidHome = Environment.GetEnvironmentVariable("ANDROID_HOME");
        _adb = await Adb.ConnectAsync(androidHome, run.Device, cancellationToken);
        var coldStarted = false;
        if (Emulator.NeedsColdStartFor3R(_adb.Serial))
        {
            // Always a cold start on the emulator (gate 4.5a): a Quick Boot left Android's own apps hanging a minute later.
            var log = LocalFolders.EmulatorLog;
            var serial = await Emulator.RestartColdAsync(androidHome, log, Environment.GetEnvironmentVariable("PL_EMULATOR_WINDOW") == "1", run.Note, cancellationToken);
            run.Check(true, $"The emulator is started cold for this check ({serial}, no Quick Boot snapshot)");
            _adb = await Adb.ConnectAsync(androidHome, serial, cancellationToken);
            coldStarted = true;
        }

        _app = new PhoneApp(_adb);
        _isEmulator = Emulator.IsEmulator(_adb.Serial);
        run.Check(true, $"One device is connected ({_adb.Serial})");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, cancellationToken);

        _tool = new DeviceStateTool(_adb, Path.Combine(StorageCopy.DefaultParent, "device-state"));
        await RestoreLeftoverAsync(_tool, run, cancellationToken);

        _baseline = await _tool.CaptureBaselineAsync(cancellationToken);
        _tool.Save(_baseline); // BEFORE the first change
        run.Note($"device state saved to {_tool.StateFile} (physical size {_baseline.PhysicalSize}, physical density {_baseline.PhysicalDensity}, text size: {_baseline.FontScale ?? "not set"})");
        foreach (var warning in _baseline.StartWarnings())
        {
            run.Note($"WARNING: {warning}");
        }

        _d = new PhoneDriver(run, _adb, _app, _credentials, cancellationToken) { AfterColdStart = coldStarted };
        try
        {
            await DescribeDeviceAsync();
            await RunAllAsync();
        }
        catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException or IOException)
        {
            run.Check(false, $"The check could not go on: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            await CleanUpAsync();
        }

        var folder = Path.Combine(run.OutputFolder, $"report-{_deviceName}.md");
        await File.WriteAllTextAsync(folder, _report.ToMarkdown(Intro()), CancellationToken.None);
        run.Note($"report: {folder}");
        run.Note($"found {_report.ProblemCount} problem(s) and {_report.WarningCount} warning(s) on {_report.ScreensMeasured} screen(s)");
        foreach (var line in _report.ConsoleLines().Distinct().Take(400))
        {
            Console.WriteLine($"PROBLEM {line}");
        }

        if (!_reportOnly)
        {
            run.Check(_report.ProblemCount == 0, $"No layout problems ({_report.ProblemCount} found; see report.md)");
        }

        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "No temp copy is left behind");
    }

    private string Intro() =>
        $"Device: **{_deviceName}** (Android {_androidVersion}, WebView {_webViewVersion}, serial `{_adb.Serial}`). "
        + "Rules: R1 not off the screen, R2 not cut off, R3 nothing overlaps, R4 safe area and no double gap, R5 edge colours and visible icons, "
        + "R6 keyboard (the focused field and its button), R7 buttons 44 x 44 dp, R9 a question dialog fits on the screen. The app was NOT changed. Screenshots are in the folder of each pretend phone next to this file.";

    // =====================================================================================================================
    // the device
    // =====================================================================================================================

    private static async Task RestoreLeftoverAsync(DeviceStateTool tool, CheckRun run, CancellationToken token)
    {
        var leftover = tool.ReadLeftover();
        if (leftover is null)
        {
            return;
        }

        run.Note($"a state file of an earlier run was found (saved {leftover.SavedAtUtc:u}): the device is put back FIRST");
        var problems = new List<string>();
        var differences = await tool.RestoreAsync(leftover, problems, token);
        run.Check(differences.Count == 0, "The device was put back as the earlier run left it " + (differences.Count == 0 ? "" : string.Join("; ", differences)));
        if (differences.Count == 0)
        {
            tool.DeleteStateFile();
        }
    }

    private async Task DescribeDeviceAsync()
    {
        _androidVersion = await _app.AndroidVersionAsync(_token);
        var model = (await _adb.RunAsync(["shell", "getprop", "ro.product.model"], _token)).Trim();
        _deviceName = _isEmulator ? "emulator" : SafeName(model);
        var webView = await _adb.RunAsync(["shell", "dumpsys", "webviewupdate"], _token);
        var version = System.Text.RegularExpressions.Regex.Match(webView, @"Current WebView package \(name, version\): \(\S+, ([\d.]+)\)");
        _webViewVersion = version.Success ? version.Groups[1].Value : "unknown";
        _run.Note($"{_deviceName}: Android {_androidVersion}, WebView {_webViewVersion}");
        Directory.CreateDirectory(Path.Combine(_run.OutputFolder, _deviceName));
    }

    private static string SafeName(string text) =>
        System.Text.RegularExpressions.Regex.Replace(string.IsNullOrWhiteSpace(text) ? "phone" : text, @"[^A-Za-z0-9_-]", "_");

    /// <summary>Puts every setting back, reads it again, and FAILS if anything is different. Then the temp servers, links and folders go.</summary>
    private async Task CleanUpAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(_backupTouched ? 9 : 4)); // the backup clean-up installs the app new
        var cleanup = limit.Token;
        var run = _run;

        // 1. The device first: it is the thing that must never stay changed.
        var problems = new List<string>();
        IReadOnlyList<string> differences = ["could not read the device again"];
        try
        {
            await _app.StopAsync(cleanup);
            differences = await _tool.RestoreAsync(_baseline, problems, cleanup);
        }
        catch (Exception ex) when (ex is VisualCheckException or OperationCanceledException)
        {
            problems.Add(ex.Message.Split('\n')[0]);
        }

        run.Check(differences.Count == 0,
            "The device is back as it was (screen size, density, text size, rotation, camera and navigation, Do Not Disturb, stay awake)"
            + (differences.Count == 0 ? "" : ": " + string.Join("; ", differences)));
        foreach (var problem in problems)
        {
            run.Note($"restore command said: {problem}");
        }

        if (differences.Count == 0)
        {
            _tool.DeleteStateFile();
        }
        else
        {
            var message = $"THE DEVICE IS NOT BACK AS IT WAS: {string.Join("; ", differences)}. The state is kept in {_tool.StateFile}; run --check 3.R-restore to try again.";
            Console.Error.WriteLine(message);
            run.Note(message);
        }

        if (_backupTouched)
        {
            await CleanUpBackupAsync(cleanup);
        }

        // 2. The phone's app, links and this computer's servers.
        await TryAsync(async () =>
        {
            await _app.StopAsync(cleanup);
            await _app.ClearSavedSettingsAsync(cleanup);
            await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} rm -rf {KeepFolder} {KeyChangedFolder}"], cleanup);
            run.Check(true, "The phone is clean again: the app's saved server address and login are deleted");
        });
        await TryAsync(async () =>
        {
            await _d.StartAppAsync();
            run.Check(await _d.WaitAsync("connect-title"), "The app starts on the Connect screen: no server, not logged in");
            await _d.CloseViewAsync();
            await _app.StopAsync(cleanup);
        });

        // With the clean-up token, not the check's own: after Ctrl+C that one is cancelled and the links would stay.
        foreach (var port in _d.Links.ToList())
        {
            await TryAsync(() => _adb.RunAsync(PhoneInput.RemoveReverseArguments(port), cleanup));
        }

        var remaining = "";
        await TryAsync(async () => remaining = await _adb.RunAsync(["reverse", "--list"], cleanup));
        var ports = new[] { _phonePortA, _phonePortB, _library?.Server.Address.Port ?? 0, _serverB?.Address.Port ?? 0 }.Where(port => port != 0);
        run.Check(!ports.Any(port => remaining.Contains($"tcp:{port}", StringComparison.Ordinal)), "No link between the phone and this computer is left (adb reverse --list)");

        await TryAsync(async () => await DeleteDownloadsAsync(cleanup));

        if (_serverB is not null)
        {
            await TryAsync(async () =>
            {
                await _serverB.DisposeAsync();
                run.Check(_serverB.ProcessGone && _serverB.PortFree && _serverB.FolderDeleted, "The second server is stopped, its port is free and its folder is deleted");
            });
        }

        if (_library is not null)
        {
            await TryAsync(async () =>
            {
                var server = _library.Server;
                await _library.DisposeAsync();
                run.Check(server.ProcessGone && server.PortFree && server.FolderDeleted, "The library server is stopped, its port is free and its folder is deleted");
            });
        }
    }

    private static async Task TryAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException or OperationCanceledException or IOException)
        {
            Console.Error.WriteLine($"clean-up step failed: {ex.Message.Split('\n')[0]}");
        }
    }

    /// <summary>
    /// The viewer's Download puts files into the phone's Download folder (the long-named photo, or whichever picture is open). The new ones with
    /// a name of the check's own library are deleted (<see cref="DownloadCleanup"/>); what was there before the run is left alone.
    /// </summary>
    private async Task DeleteDownloadsAsync(CancellationToken token)
    {
        if (_downloadsAtStart is null)
        {
            return; // the run stopped before it listed the folder: it has downloaded nothing
        }

        foreach (var name in DownloadCleanup.ToDelete(_downloadsAtStart, await _app.ListDownloadNamesAsync(token)))
        {
            await _app.DeleteDownloadAsync(name, token);
        }
    }

    // =====================================================================================================================
    // the whole run
    // =====================================================================================================================

    private async Task RunAllAsync()
    {
        var run = _run;
        await _app.KeepScreenOnWhilePluggedInAsync(_token);
        await _app.BlockNotificationsAsync(_token);
        run.Note("the screen is kept on and Do Not Disturb is on (the old settings are put back at the end)");
        _downloadsAtStart = await _app.ListDownloadNamesAsync(_token);
        _working = await _tool.CaptureAsync(_token); // the state the check works from; between two pretend phones the device goes back to it

        var ffmpeg = FfmpegTools.FindOnPath();
        if (ffmpeg is null)
        {
            _report.Skipped("No FFmpeg on the PATH: the library has no video, so the viewer is not seen with a video.");
        }

        _library = await ScreenFitLibrary.CreateAsync(run, _repoRoot, _credentials, ServerName, ffmpeg, _token);
        (_copyB, _serverB) = await ScreenFitLibrary.CreateEmptyServerAsync(run, _repoRoot, OtherServerName, _token);
        _phonePortA = _library.Server.Address.Port;
        _phonePortB = _serverB.Address.Port;
        await _d.LinkAsync(_phonePortA, _library.Server.Address.Port);
        await _d.LinkAsync(_phonePortB, _serverB.Address.Port);
        run.Check(true, $"The phone reaches the servers over the USB cable (adb reverse): library {_phonePortA}, other server {_phonePortB}");
        await _library.FillTrashAsync();

        var (installed, tail) = await PhoneApp.InstallAsync(_repoRoot, _adb, _token);
        run.Check(installed, "The app builds and installs on the device (dotnet build -t:Install)");
        if (!installed)
        {
            run.Note(tail);
            return;
        }

        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, _token);

        // The first login happens ONCE, with the device as it is; its saved login is kept in the app's folder and put back for every pretend phone.
        await FirstLoginAsync();

        var all = _isEmulator ? DeviceProfiles.EmulatorList : DeviceProfiles.PhoneList;
        var names = Environment.GetEnvironmentVariable("PL_CHECK_3R_PROFILES");
        var profiles = DeviceProfiles.Only(all, names);
        var variants = _isEmulator && Environment.GetEnvironmentVariable("PL_CHECK_3R_NO_VARIANTS") != "1"
            ? DeviceProfiles.VariantsWanted(names)
            : [];
        _stepCount = profiles.Count + (variants.Count * 2);
        _stepNumber = 0;
        _runClock = System.Diagnostics.Stopwatch.StartNew();
        var serverOffDone = false;
        foreach (var profile in profiles)
        {
            _token.ThrowIfCancellationRequested();
            // The server-off and the turn-while-open steps run once per device, on the common upright phone (P3, or P0 for a phone that cannot pretend).
            var extras = !serverOffDone && (profile.Name == "P3" || (!_isEmulator && profile.Name == "P0"));
            var done = await RunProfileAsync(profile, full: !_onlyKeyBox, extras && !_onlyKeyBox);
            if (done && extras)
            {
                serverOffDone = true;
            }
        }

        foreach (var (variantName, overlay, _) in variants)
        {
            await RunVariantAsync(variantName, overlay);
        }

        foreach (var line in _d.ConsoleProblems.Distinct().Take(20))
        {
            _report.Note($"app console: {line}");
        }
    }

    /// <summary>Connect and log in once (real taps and the phone's keyboard), then keep the saved login in the app's folder.</summary>
    private async Task FirstLoginAsync()
    {
        var run = _run;
        await _d.StopAndClearAsync();
        await _d.StartAppAsync();
        run.Check(await _d.WaitAsync("connect-title"), "A first start shows Connect");
        await _d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{_phonePortA}");
        await _d.TapAsync("[data-testid=connect-button]");
        run.Check(await _d.WaitAsync("server-name"), "Connect leads to Login");
        await _d.LogInAsync();
        var inApp = await _d.WaitAsync("tab-photos", 30);
        await _d.CloseOtherWindowAsync("login");
        run.Check(inApp, "Login opens Photos");
        await WaitForSavedKeyAsync();
        await _d.CloseViewAsync();
        await _app.StopAsync(_token);
        await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'rm -rf {KeepFolder}; cp -r shared_prefs {KeepFolder}'"], _token);
        var kept = await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} ls {KeepFolder}"], _token);
        run.Check(!string.IsNullOrWhiteSpace(kept), "The saved login is kept in the app's folder (put back for every pretend phone; nothing leaves the phone)");
        await KeepLoginWithAnotherKeyAsync();
    }

    private async Task PutLoginBackAsync(string folder = KeepFolder)
    {
        await _app.StopAsync(_token);
        await _adb.RunAsync(["shell", $"run-as {PhoneApp.PackageId} sh -c 'rm -rf shared_prefs; cp -r {folder} shared_prefs'"], _token);
    }

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
