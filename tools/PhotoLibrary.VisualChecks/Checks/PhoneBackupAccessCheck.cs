using System.Globalization;
using System.Net.Http.Json;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.VisualChecks.Phone;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.8 (backup on the phone), the check of the real phone side. Built step by step: this file holds Part A of step 3.8b.
/// <para>
/// <b>Part A: permissions and the real photo list.</b> The phone is connected by USB, USB debugging on, screen on and unlocked,
/// <c>ANDROID_HOME</c> set; <c>--device &lt;serial&gt;</c> when the phone and the emulator are both connected. Its own small NEW server
/// (<c>.devdata</c> is never opened, the dev server does not need to run), reached over <c>adb reverse</c> through a <see cref="LinkProxy"/>.
/// Every tap is a REAL finger tap (<c>adb shell input tap</c>), Android's permission questions are answered by tapping their real buttons
/// (found with <c>uiautomator dump</c>), the page is read through the WebView's debug link. Steps:
/// A1 the "Set up backup" screen with nothing allowed (Settings opens it, Back goes back to Settings);
/// A2 refusing the photo location (Android asks, then stops asking: the button becomes "Open settings", which opens the Settings app);
/// A3 allowing everything (on Android 14+ first "Select photos and videos", then "Allow all"; photos, the place in photos, notifications);
/// A4 the real photo list (MediaStore): made-up JPEGs with a place (GPS) are pushed to the phone, listed (size, dates, id), an item that is
/// still being written is listed on purpose, the ORIGINAL is read byte for byte (and from an offset), a read WITHOUT the original is
/// different and has no place (the negative control), and every item's listed size is compared with the real file size (the audit);
/// A5 (emulator only: Android lets the shell take a permission away there) the photo location taken away: reads of originals stop.
/// At the end the phone is put back: the test pictures and the test item are deleted, the app is installed again with no permissions
/// and no saved settings, no <c>adb reverse</c> link, the screen and Do Not Disturb settings as they were.
/// </para>
/// </summary>
public sealed partial class PhoneBackupAccessCheck : IVisualCheck
{
    private const string ServerName = "Backup PC";
    private const string PhoneFolder = "/sdcard/DCIM/PL-check-3-8";
    private const string PendingFolder = "/sdcard/Pictures/PL-check-3-8"; // where the app puts its "still being written" test item

    public string Name => "3.8";

    public string Description =>
        "Backup on the phone (task 3.8): Part A permissions + the real photo list (MediaStore) + the old-WebView message; Part B the real backup run (foreground service, notification, locks, watchers, Stop, resume) and the Backup tab (progress, Stop, the three lists, Wi-Fi setting, battery card, log out and change server); Part C screen off + Doze, swiped away, Android's time limit; Part D (real phone) the real Wi-Fi off and on in the middle of an upload over port 5081; Part R (real phone) the Release app driven with uiautomator and real taps";

    public bool NeedsLogin => false;

    private CheckRun _run = null!;
    private PhoneDriver _d = null!;
    private PhoneApp _app = null!;
    private Adb _adb = null!;
    private DevCredentials _credentials = null!;
    private CancellationToken _token;
    private string _repoRoot = "";
    private bool _isEmulator;
    private int _api;
    private StorageCopy? _copy;
    private CopyServer? _server;
    private LinkProxy? _proxy;
    private string _tempFolder = "";
    private readonly List<string> _phoneFiles = [];
    // The test files pushed by a step and not yet taken off again (gate 3.9c, attempt 7: a step that aborted left its big file on the phone).
    private readonly List<TestFile> _openFiles = [];
    private bool _installedNew;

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

        // PL_CHECK_38_PARTS picks parts (for hunting a failure; a partial run is not a formal run). A formal run is A, B, C on an emulator and
        // A, B, C, D, R on a real phone (D needs the real Wi-Fi of a phone, R the phone the owner uses).
        var onEmulator = Emulator.IsEmulator(run.Device ?? "");
        var formalParts = onEmulator ? new[] { "A", "B", "C" } : ["A", "B", "C", "D", "R"];
        // Check 4.9 Part B (task 4.9f) uses this class for the phone, the test files and the clean-up, with its own steps only.
        var parts = _encryption ? ["H"] : _automatic ? ["J"] : _newAddress ? ["N"] : (Environment.GetEnvironmentVariable("PL_CHECK_38_PARTS") ?? string.Join(",", formalParts)).ToUpperInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var ownStepsOnly = _newAddress || _encryption || _automatic;
        if (!ownStepsOnly && parts.Except(["A", "B", "C", "D", "R"]).Any())
        {
            run.Note($"parts {string.Join(", ", parts.Except(["A", "B", "C", "D", "R"]))} do not exist (the parts are A, B, C, D, R)");
        }

        if (!ownStepsOnly && !parts.Intersect(["A", "B", "C", "D", "R"]).Any())
        {
            run.Skip("No part of A, B, C, D, R was asked for (PL_CHECK_38_PARTS)");
            return;
        }

        if (!ownStepsOnly && formalParts.Except(parts).Any())
        {
            run.Note($"NOT a formal run: only the parts {string.Join(", ", parts)} were asked for (PL_CHECK_38_PARTS)");
        }

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        _adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        _app = new PhoneApp(_adb);
        _isEmulator = Emulator.IsEmulator(_adb.Serial);
        _api = await _app.ApiLevelAsync(cancellationToken);
        run.Check(true, $"One phone is connected ({_adb.Serial}{(_isEmulator ? ", the emulator" : "")}), Android {await _app.AndroidVersionAsync(cancellationToken)} (API {_api})");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, cancellationToken);
        _d = new PhoneDriver(run, _adb, _app, _credentials, cancellationToken);
        _tempFolder = Directory.CreateTempSubdirectory("pl38-pictures-").FullName;

        string? oldStayAwake = null;
        string? oldDnd = null;
        try
        {
            await (_encryption ? PrepareEncryptionServerAsync() : _automatic ? PrepareAutomaticServerAsync() : _newAddress ? PrepareHomeServerAsync() : PrepareServerAsync());

            oldStayAwake = await _app.StayAwakeSettingAsync(cancellationToken);
            await _app.KeepScreenOnWhilePluggedInAsync(cancellationToken);
            oldDnd = await _app.DoNotDisturbModeAsync(cancellationToken);
            await _app.BlockNotificationsAsync(cancellationToken);
            run.Note("the screen is kept on and Do Not Disturb is on (the old settings are put back at the end)");

            if (!await FreshInstallAsync("the Debug app is installed new (no saved settings, no permissions)"))
            {
                return;
            }

            await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, cancellationToken);
            _native = await DetectOldWebViewAsync();

            try
            {
                if (_newAddress)
                {
                    await GuardTestFilesAsync(NewAddressStepsAsync, dropAlways: true);
                }

                if (_encryption)
                {
                    await EncryptionStepsAsync();
                }

                if (_automatic)
                {
                    await AutomaticStepsAsync();
                }

                if (parts.Contains("A"))
                {
                    await PartAAsync();
                }

                if (parts.Contains("B") || parts.Contains("C"))
                {
                    await PartsBCAsync(parts.Contains("B"), parts.Contains("C"));
                }

                if (parts.Contains("D"))
                {
                    if (!_backupPrepared && !_native && !await PrepareBackupAsync())
                    {
                        run.Check(false, "D. The backup could not be made ready (see above)");
                    }
                    else
                    {
                        await GuardTestFilesAsync(PartDAsync, dropAlways: true);
                    }
                }

                if (parts.Contains("R"))
                {
                    await GuardTestFilesAsync(PartRAsync);
                }
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException)
            {
                // One step that cannot go on must not hide the clean-up and the closing checks.
                run.Check(false, $"The check could not go on: {ex.Message.Split('\n')[0]}");
                if (_d.HasPage)
                {
                    await _d.ShotAsync("stopped");
                }
            }
        }
        finally
        {
            await CleanUpAsync(oldStayAwake, oldDnd);
        }

        ReportConsole();
        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "No temp copy is left behind");
    }

    private async Task PartAAsync()
    {
        if (_native)
        {
            await PartANativeAsync();
            return;
        }

        _run.Note("---- Part A: permissions and the real photo list ----");
        await LogInAsync();
        await StepA1NothingAllowedAsync();
        await StepA2RefusalAsync();

        // A permission that was refused for good cannot be given again from the app. Android keeps it for a reinstall only: start again.
        if (await FreshInstallAsync("the app is installed new again (permissions given back to Android's start state)"))
        {
            await LogInAsync();
            await StepA3AllowAsync();
            await StepA4MediaAsync();
            if (_isEmulator)
            {
                await StepA5LocationTakenAwayAsync();
            }

            await StepA6OldWebViewAsync();
        }
    }

    // =====================================================================================================================
    // the server, the link, the install, the login
    // =====================================================================================================================

    private async Task PrepareServerAsync()
    {
        var run = _run;
        _copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck38);
        _server = await CopyServer.StartAsync(_repoRoot, _copy, [], _token);

        // The phone's address stays "127.0.0.1:<proxy port>" for the whole run.
        _proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = _server.Address.Port };
        _proxy.Start();

        using (var setupHttp = new HttpClient { BaseAddress = _server.Address })
        {
            await CheckAccounts.SetUpAsync(setupHttp, _credentials, ServerName, _token);
            run.Check(true, "The check's own server is set up: an admin and the dev user as a member, made by an invite (a small new library, nothing from .devdata)");
        }

        await _d.LinkAsync(_proxy.Port, _proxy.Port);
        run.Check(true, $"The phone reaches the server over the USB cable (adb reverse): phone 127.0.0.1:{_proxy.Port} to a go-between on this computer, which passes it on to the server (port {_server.Address.Port})");
    }

    /// <summary>Uninstalls the app (Android forgets its permissions, a "refused for good" answer included) and installs the Debug app again.</summary>
    private async Task<bool> FreshInstallAsync(string what)
    {
        await _d.CloseViewAsync();
        await _app.StopAsync(_token);
        await _app.UninstallIfInstalledAsync(_token);
        var (installed, tail) = await PhoneApp.InstallAsync(_repoRoot, _adb, _token);
        _run.Check(installed, $"The Debug app builds and installs: {what}");
        if (!installed)
        {
            _run.Note(tail);
        }

        _installedNew = installed;
        return installed;
    }

    private async Task LogInAsync(string? address = null)
    {
        var d = _d;
        var run = _run;
        await d.StopAndClearAsync();
        await d.StartAppAsync();
        run.Check(await d.WaitAsync("connect-title"), "A first start shows Connect");
        await d.TypeAsync("[data-testid=server-address]", address ?? _homeAddress ?? $"127.0.0.1:{_proxy!.Port}");
        await d.TapAsync("[data-testid=connect-button]");
        run.Check(await d.WaitAsync("server-name"), "Connect leads to Login");
        await d.LogInAsync();
        var inApp = await d.WaitAsync("tab-photos", 30);
        await d.CloseOtherWindowAsync("login");
        run.Check(inApp, "Login opens Photos");
    }

    // =====================================================================================================================
    // closing
    // =====================================================================================================================

    private async Task CleanUpAsync(string? oldStayAwake, string? oldDnd)
    {
        var run = _run;
        try
        {
            if (_d.HasPage)
            {
                await _d.CloseViewAsync();
            }

            await _app.StopAsync(CancellationToken.None);

            // Battery simulation, Doze, Wi-Fi and the time-limit setting (parts B and C): always put back first.
            await RestoreServicePartsAsync();

            // The test pictures on the phone: the files go, and so do their rows in Android's photo list.
            await RemoveTestMediaAsync(CancellationToken.None);
            await RemoveCameraFilesAsync(CancellationToken.None);

            // The app is put back as a fresh install: no permissions, no saved settings. (A reinstall is the only way on a phone that does not let
            // the shell take a permission away.)
            await _app.UninstallIfInstalledAsync(CancellationToken.None);
            var (installed, tail) = await PhoneApp.InstallAsync(_repoRoot, _adb, CancellationToken.None);
            run.Check(installed, "The app is installed again, new: no permission is given and nothing is saved (the phone is as it was before the check)");
            if (!installed)
            {
                run.Note(tail);
            }

            foreach (var port in _d.Links.ToList())
            {
                await _d.UnlinkAsync(port);
            }

            var reverse = await _adb.RunAsync(["reverse", "--list"], CancellationToken.None);
            run.Check(!reverse.Contains("tcp:", StringComparison.Ordinal), "No adb reverse link is left on the phone");

            if (oldStayAwake is not null)
            {
                await _app.RestoreStayAwakeAsync(oldStayAwake, CancellationToken.None);
            }

            if (oldDnd is not null)
            {
                await _app.RestoreDoNotDisturbAsync(oldDnd, CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is VisualCheckException or IOException or OperationCanceledException)
        {
            run.Check(false, $"The phone could not be put back: {ex.Message}");
        }

        if (_proxy is not null)
        {
            await _proxy.DisposeAsync();
        }

        if (_secureProxy is not null)
        {
            await _secureProxy.DisposeAsync();
        }

        if (_server is not null)
        {
            await _server.DisposeAsync();
            run.Check(_server.ProcessGone && _server.PortFree && _server.FolderDeleted, "The server is stopped, its port is free and its temp folder is deleted");
        }

        foreach (var copy in _encryptionCopies)
        {
            copy.Delete(); // the libraries of check 5.4 (the last one is gone with its server already)
        }

        foreach (var stopped in _stoppedServers)
        {
            run.Check(stopped.ProcessGone && stopped.PortFree, "A server that was restarted during the check is stopped and its port is free");
        }

        try
        {
            Directory.Delete(_tempFolder, recursive: true);
        }
        catch (IOException)
        {
            run.Note($"could not delete {_tempFolder}");
        }
    }

    private void ReportConsole()
    {
        var expected = _d.TimedConsoleProblems.Where(_serverStops.IsExpected).ToList();
        var problems = _d.TimedConsoleProblems.Where(problem => !_serverStops.IsExpected(problem)).Select(problem => $"{problem.TimeUtc.ToLocalTime():HH:mm:ss} {problem.Line}").ToList();
        if (expected.Count > 0)
        {
            _run.Note($"console: {expected.Count} \"502 (Cannot reach the server)\" line(s) while the check had stopped the server on purpose ({string.Join(", ", expected.Select(problem => problem.TimeUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)))})");
        }

        _run.Check(problems.Count == 0, $"The app's page wrote no console error or warning ({problems.Count}){(problems.Count > 0 ? ": " + string.Join(" | ", problems.Take(5)) : "")}");
    }

    /// <summary>The test folder of the phone is deleted, and Android is told, so the rows of the pictures leave its photo list too.</summary>
    private async Task RemoveTestMediaAsync(CancellationToken token)
    {
        var listing = await _adb.RunAsync(["shell", $"ls {PhoneFolder} 2>/dev/null; true"], token);
        var names = listing.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        await _adb.RunAsync(["shell", $"rm -rf {PhoneFolder} {PendingFolder}"], token);

        // The rows of the pictures: the media scanner notices that the files are gone when it is asked about their paths.
        foreach (var name in names.Concat(_phoneFiles.Select(Path.GetFileName)!).Distinct())
        {
            await _adb.RunAsync(["shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", $"file://{PhoneFolder}/{name}"], token);
        }

        var left = await _adb.RunAsync(["shell", $"ls {PhoneFolder} 2>/dev/null; true"], token);
        _run.Check(string.IsNullOrWhiteSpace(left), "The phone is clean: the test pictures are deleted from the phone");
    }
}
