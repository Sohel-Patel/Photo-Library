using System.Globalization;
using System.Security.Cryptography;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.8c, check 3.8 <b>Part B</b> (the real backup run: foreground service, notification, locks, watchers, Stop, resume) and
/// <b>Part C</b> (the phone's own saving rules: screen off + Doze, swiped away from the recent apps, Android's time limit).
/// The Backup tab is task 3.8d, so these parts start, stop and read the REAL backup (the same controller, service, notification, locks and
/// watchers) through the Debug-only receiver (<c>adb shell am broadcast</c>, answers in the log tag PLBACKUP). What the system says is
/// read from the system itself (<c>dumpsys power</c>, <c>dumpsys wifi</c>, <c>dumpsys activity services</c>, <c>dumpsys notification</c>),
/// never from the app's own words: after EVERY ending the check proves that no wake lock and no Wi-Fi lock is still held.
/// Everything the check changes on the phone (battery simulation, Doze, Do Not Disturb, stay awake, Wi-Fi, the test media, the Android
/// time-limit setting) is put back in the clean-up, also after a failure.
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    private const string BackupReceiver = "com.suhel.photos/com.suhel.photos.DebugBackupReceiver";
    private const string ServiceName = "BackupForegroundService";
    private const int NotificationId = 3801;

    /// <summary>The answer after a run has its own id (owner's hand test 2026-12-29: an update of 3801 to the answer could be dropped by Android).</summary>
    private const int EndedNotificationId = 3802;
    private int _backupCommandId = 1000;
    private bool _touchedBattery;
    private bool _touchedDoze;
    private bool _touchedWifi;
    private bool _touchedTimeLimit;
    private readonly List<TestFile> _uploadedFiles = [];

    /// <summary>Megabytes of the big test file of each scenario: long enough to act on while it uploads, short enough to wait for.</summary>
    private int BigMegabytes => _isEmulator ? 60 : 80;

    // =====================================================================================================================
    // the Debug commands
    // =====================================================================================================================

    /// <summary>Sends one Debug backup command by broadcast and reads its answer from the log (tag PLBACKUP).</summary>
    private async Task<string> BackupCommandAsync(string command, TimeSpan? timeout = null, bool quiet = false)
    {
        var id = ++_backupCommandId;
        var stop = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(40));
        var marker = $"#{id.ToString(CultureInfo.InvariantCulture)} ";
        for (var attempt = 1; ; attempt++)
        {
            await _adb.RunAsync(["shell", $"am broadcast -n {BackupReceiver} --es command '{command}' --ei id {id.ToString(CultureInfo.InvariantCulture)}"], _token);
            string? answer = null;
            while (DateTime.UtcNow < stop && answer is null)
            {
                await Task.Delay(300, _token);
                var log = await _adb.RunAsync(["logcat", "-d", "-s", "PLBACKUP:I"], _token);
                foreach (var line in log.Split('\n'))
                {
                    var at = line.IndexOf("PLBACKUP", StringComparison.Ordinal);
                    var from = at < 0 ? -1 : line.IndexOf(marker, at, StringComparison.Ordinal);
                    if (from >= 0)
                    {
                        answer = line[(from + marker.Length)..].Trim();
                    }
                }
            }

            if (answer is null)
            {
                throw new VisualCheckException($"The Debug command \"{command}\" did not answer (no PLBACKUP line #{id} in the log).");
            }

            if (answer.Contains("the app is not ready", StringComparison.Ordinal) && attempt < 6)
            {
                await Task.Delay(1500, _token);
                stop = DateTime.UtcNow + TimeSpan.FromSeconds(40);
                continue;
            }

            if (!quiet)
            {
                _run.Note($"> {command}  =>  {answer}");
            }

            return answer;
        }
    }

    private async Task<BackupStatusView> StatusAsync()
    {
        var text = await BackupCommandAsync("status", quiet: true);
        return BackupStatusView.TryParse(text) ?? throw new VisualCheckException($"The backup status could not be read: {text}");
    }

    /// <summary>Polls the status every second until <paramref name="condition"/> holds. Null when it never did.</summary>
    private async Task<BackupStatusView?> WaitStatusAsync(Func<BackupStatusView, bool> condition, TimeSpan timeout)
    {
        var stop = DateTime.UtcNow + timeout;
        BackupStatusView? last = null;
        while (DateTime.UtcNow < stop)
        {
            last = await StatusAsync();
            if (condition(last))
            {
                return last;
            }

            await Task.Delay(700, _token);
        }

        _run.Note($"(waited {timeout.TotalSeconds:0} s; the last status was: {last})");
        return null;
    }

    // =====================================================================================================================
    // what the SYSTEM says
    // =====================================================================================================================

    private async Task<(bool Wake, bool Wifi)> SystemLocksAsync()
    {
        var power = await _adb.RunAsync(["shell", "dumpsys", "power"], _token);
        var wifi = await _adb.RunAsync(["shell", "dumpsys", "wifi"], _token);
        return (BackupServiceProbe.WakeLockHeld(power), BackupServiceProbe.WifiLockHeld(wifi));
    }

    private async Task<bool> ServiceRunningAsync()
    {
        var text = await _adb.RunAsync(["shell", "dumpsys", "activity", "services", PhoneApp.PackageId], _token);
        return text.Contains(ServiceName, StringComparison.Ordinal) && !text.Contains("(nothing)", StringComparison.Ordinal);
    }

    private async Task<string?> NotificationAsync(int id = NotificationId) =>
        BackupServiceProbe.NotificationBlock(await _adb.RunAsync(["shell", "dumpsys", "notification", "--noredact"], _token), PhoneApp.PackageId, id);

    /// <summary>After EVERY ending: no wake lock and no Wi-Fi lock is held (the system's view), the service is gone, and the app agrees.</summary>
    private async Task AssertNothingHeldAsync(string label, bool askTheApp = true)
    {
        // The service ends a moment after the run; give Android a few seconds to say so.
        (bool Wake, bool Wifi) locks = (true, true);
        var service = true;
        for (var i = 0; i < 12 && (locks.Wake || locks.Wifi || service); i++)
        {
            locks = await SystemLocksAsync();
            service = await ServiceRunningAsync();
            if (locks.Wake || locks.Wifi || service)
            {
                await Task.Delay(1000, _token);
            }
        }

        _run.Check(!locks.Wake, $"{label}: no wake lock is held (dumpsys power)");
        _run.Check(!locks.Wifi, $"{label}: no Wi-Fi lock is held (dumpsys wifi)");
        _run.Check(!service, $"{label}: the foreground service is gone (dumpsys activity services)");
        if (askTheApp && await ProcessAliveAsync())
        {
            var status = await StatusAsync();
            _run.Check(!status.AppLocksHeld, $"{label}: the app agrees (it holds no lock itself)");
        }
    }

    private async Task<bool> ProcessAliveAsync() => await _app.ProcessIdAsync(_token) is not null;

    // =====================================================================================================================
    // test media
    // =====================================================================================================================

    /// <summary>A JPEG with a place, padded with random bytes after its end to <paramref name="megabytes"/> (a decoder ignores them; the server keeps the whole file).</summary>
    private TestFile MakeBigPicture(string name, int seed, int megabytes)
    {
        var path = MakePictureWithPlace(name, seed);
        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write))
        {
            var chunk = new byte[1024 * 1024];
            var random = new Random(seed);
            for (var i = 0; i < megabytes; i++)
            {
                random.NextBytes(chunk);
                stream.Write(chunk);
            }
        }

        return Describe(path, hasPlace: true, isVideo: false);
    }

    private async Task PushAsync(TestFile file)
    {
        await _adb.RunAsync(["shell", $"mkdir -p {PhoneFolder}"], _token);
        await _adb.RunAsync(["push", file.LocalPath, $"{PhoneFolder}/{file.Name}"], _token);
        _phoneFiles.Add($"{PhoneFolder}/{file.Name}");
        _openFiles.Add(file);
        var onPhone = (await _adb.RunAsync(["shell", $"stat -c %s {PhoneFolder}/{file.Name}"], _token)).Trim();
        _run.Check(onPhone == file.Size.ToString(CultureInfo.InvariantCulture), $"The test file {file.Name} is on the phone with its size ({file.Size:N0} bytes)");
        await _adb.RunAsync(["shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", $"file://{PhoneFolder}/{file.Name}"], _token);
    }

    /// <summary>
    /// Runs one step. When the step ends with an exception, every test file it pushed and did not take off again is taken off the phone and the PC
    /// (in a <c>finally</c>), so the next steps never find leftovers that a backup would send too (gate 3.9c, attempt 7). With
    /// <paramref name="dropAlways"/> the files are also taken off when the step simply returns early.
    /// </summary>
    private async Task GuardTestFilesAsync(Func<Task> step, bool dropAlways = false)
    {
        var mark = _openFiles.Count;
        var ended = false;
        try
        {
            await step();
            ended = true;
        }
        finally
        {
            if (!ended || dropAlways)
            {
                foreach (var file in _openFiles.Skip(mark).ToList())
                {
                    await DropAsync(file);
                }
            }
        }
    }

    /// <summary>Takes a big test file off the phone and the PC again (the next scenario makes its own).</summary>
    private async Task DropAsync(TestFile file)
    {
        _openFiles.Remove(file);
        await _adb.RunAsync(["shell", $"rm -f {PhoneFolder}/{file.Name}"], CancellationToken.None);
        await _adb.RunAsync(["shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", $"file://{PhoneFolder}/{file.Name}"], CancellationToken.None);
        try
        {
            File.Delete(file.LocalPath);
        }
        catch (IOException)
        {
            // The temp folder is deleted at the end anyway.
        }
    }

    /// <summary>Every file of the server's library, by fingerprint. The library is where the server puts the originals (never changed or re-encoded).</summary>
    private HashSet<string> ServerFingerprints()
    {
        var library = Path.Combine(_copy!.StorageRoot, "library");
        var set = new HashSet<string>();
        if (!Directory.Exists(library))
        {
            return set;
        }

        foreach (var file in Directory.EnumerateFiles(library, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            set.Add(Convert.ToHexStringLower(SHA256.HashData(stream)));
        }

        return set;
    }

    private void CheckServerHas(string label, params TestFile[] files)
    {
        var onServer = ServerFingerprints();
        var missing = files.Where(f => !onServer.Contains(f.Sha)).Select(f => f.Name).ToList();
        _run.Check(missing.Count == 0, $"{label}: the server holds a byte-identical copy of {string.Join(", ", files.Select(f => f.Name))}{(missing.Count > 0 ? $" (MISSING: {string.Join(", ", missing)})" : "")}");
        _uploadedFiles.AddRange(files);
    }

    // =====================================================================================================================
    // the start of parts B and C
    // =====================================================================================================================

    private bool PermissionsGiven(string dumpsysPackage) =>
        dumpsysPackage.Contains("ACCESS_MEDIA_LOCATION: granted=true", StringComparison.Ordinal)
        && (_api < 33
            ? dumpsysPackage.Contains("READ_EXTERNAL_STORAGE: granted=true", StringComparison.Ordinal)
            : dumpsysPackage.Contains("READ_MEDIA_IMAGES: granted=true", StringComparison.Ordinal) && dumpsysPackage.Contains("READ_MEDIA_VIDEO: granted=true", StringComparison.Ordinal));

    /// <summary>Logs in, gives every permission (by the shell on the emulator, by the real questions on a phone that refuses that) and leaves the app on its screen.</summary>
    private async Task<bool> PrepareBackupAsync()
    {
        var run = _run;
        if (_native)
        {
            run.Skip("Parts B and C need the app's page to log in; this phone's WebView is too old");
            return false;
        }

        var package = await _adb.RunAsync(["shell", "dumpsys", "package", PhoneApp.PackageId], _token);
        if (!PermissionsGiven(package) && !_installedNew)
        {
            if (!await FreshInstallAsync("the app is installed new (permissions are given for the backup parts)"))
            {
                return false;
            }

            await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, _token);
        }

        await LogInAsync();

        package = await _adb.RunAsync(["shell", "dumpsys", "package", PhoneApp.PackageId], _token);
        if (!PermissionsGiven(package))
        {
            if (_isEmulator)
            {
                string[] grants = _api >= 33
                    ? ["READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "ACCESS_MEDIA_LOCATION", "POST_NOTIFICATIONS", .. _api >= 34 ? new[] { "READ_MEDIA_VISUAL_USER_SELECTED" } : []]
                    : ["READ_EXTERNAL_STORAGE", "ACCESS_MEDIA_LOCATION"];
                foreach (var permission in grants)
                {
                    await _adb.RunAsync(["shell", "pm", "grant", PhoneApp.PackageId, $"android.permission.{permission}"], _token);
                }
            }
            else
            {
                await StepA3AllowAsync(); // the real Android questions, answered with real taps
            }
        }

        package = await _adb.RunAsync(["shell", "dumpsys", "package", PhoneApp.PackageId], _token);
        run.Check(PermissionsGiven(package), "The app may read all photos and videos and their place (given for the backup parts)");

        await _d.CloseViewAsync(); // the page is not needed any more: the backup is driven by the Debug commands
        await _app.StopAsync(_token);
        await _app.OpenFromLauncherAsync(_token);
        await Task.Delay(3000, _token);
        await _adb.RunAsync(["logcat", "-c"], _token);

        // "Backup now" needs the server to be ON as the app sees it (its chip): wait for the first answer.
        var stop = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        var whyNot = "";
        while (DateTime.UtcNow < stop)
        {
            whyNot = await BackupCommandAsync("why-not", quiet: true);
            if (whyNot == "can start")
            {
                break;
            }

            await Task.Delay(2000, _token);
        }

        run.Check(whyNot == "can start", $"The backup rules say \"Backup now\" may start (logged in, all allowed, server on) ({whyNot})");

        // A new install backs up "Camera only" (task 5.2d); the test files of these parts are not in the camera folder.
        var choice = await BackupCommandAsync("choice everything");
        run.Check(choice == "choice=Everything", $"These parts back up \"Everything\" ({choice})");
        _backupPrepared = whyNot == "can start";
        return _backupPrepared;
    }

    private const long Megabyte = 1024 * 1024;

    /// <summary>More than one upload piece (8 MB) plus some: after this many bytes were handed over, at least one whole piece is on the server.</summary>
    private const long WholePieceMegabytes = 12;

    // =====================================================================================================================
    // parts B and C
    // =====================================================================================================================

    private async Task PartsBCAsync(bool partB, bool partC)
    {
        var run = _run;
        run.Note("---- Parts B and C: the real backup run (service, notification, locks, watchers) and the phone's saving rules ----");
        if (!await PrepareBackupAsync())
        {
            return;
        }

        // PL_CHECK_38_ONLY_TAB=1 runs only the steps of the Backup tab (B5 to B12), for hunting a failure (not a formal run).
        var onlyTab = Environment.GetEnvironmentVariable("PL_CHECK_38_ONLY_TAB") == "1";
        if (onlyTab)
        {
            run.Note("NOT a formal run: only the steps of the Backup tab (B5 to B12) were asked for (PL_CHECK_38_ONLY_TAB)");
        }

        // PL_CHECK_38_ONLY_STEPS=B3,C2 runs only those old steps (for hunting a failure; not a formal run).
        var only = (Environment.GetEnvironmentVariable("PL_CHECK_38_ONLY_STEPS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (only.Length > 0)
        {
            run.Note("NOT a formal run: only the steps " + string.Join(", ", only) + " were asked for (PL_CHECK_38_ONLY_STEPS)");
            if (only.Contains("B3")) { await GuardTestFilesAsync(StepB3StopFromTheNotificationAsync); }
            if (only.Contains("C2")) { await GuardTestFilesAsync(StepC2SwipedAwayAsync); }
            return;
        }

        if (partB && !onlyTab)
        {
            await GuardTestFilesAsync(StepB1RunAndCompleteAsync);
            await GuardTestFilesAsync(StepB2SecondRunAsync);
            await GuardTestFilesAsync(StepB3StopFromTheNotificationAsync);
            await GuardTestFilesAsync(StepB4BatteryAndWifiAsync);
        }

        if (partB)
        {
            // B5 to B12: the real Backup tab, with real taps (task 3.8d).
            await StepsBackupTabAsync();
        }

        if (partC && !onlyTab)
        {
            await GuardTestFilesAsync(StepC1ScreenOffAndDozeAsync);
            await GuardTestFilesAsync(StepC2SwipedAwayAsync);
            await GuardTestFilesAsync(StepC3AndroidTimeLimitAsync);
        }
    }
}

public sealed partial class PhoneBackupAccessCheck
{
    /// <summary>
    /// The type the installed app declares for its service, read from the APK on the phone (<c>aapt2 dump xmltree</c>). Some Android versions
    /// (ColorOS 13) print no type in <c>dumpsys activity services</c>, so the APK's own manifest is the one place to look; Android 14+ also
    /// REFUSES to start a service whose declared type does not fit, which the passing start shows.
    /// </summary>
    private async Task<int?> ServiceTypeFromManifestAsync()
    {
        var aapt2 = Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "packs", "Microsoft.Android.Sdk.Windows"), "aapt2.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (aapt2 is null)
        {
            return null;
        }

        var path = (await _adb.RunAsync(["shell", "pm", "path", PhoneApp.PackageId], _token)).Split('\n')[0].Replace("package:", "", StringComparison.Ordinal).Trim();
        var local = Path.Combine(_tempFolder, "installed-base.apk");
        await _adb.RunAsync(["pull", path, local], _token);
        var info = new System.Diagnostics.ProcessStartInfo(aapt2) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in new[] { "dump", "xmltree", "--file", "AndroidManifest.xml", local })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(info)!;
        var text = await process.StandardOutput.ReadToEndAsync(_token);
        await process.WaitForExitAsync(_token);
        return BackupServiceProbe.ForegroundServiceType(text, ServiceName);
    }
}
