using System.Globalization;
using System.Text.RegularExpressions;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Check 5.3 <b>Part A</b> (task 5.3c): Android's jobs for the automatic backup, on the EMULATOR (Android 16, and again on Android 10, where the app's
/// page cannot run: everything here goes without it). The jobs are the app's real ones, started early with <c>cmd jobscheduler run</c>. What happened
/// is read from the server's log and library, from <c>dumpsys</c>, and from the one line that every job writes to the phone's log.
/// The server's logins last 1 minute, so the jobs must renew the login all the time: at the end the phone is still logged in.
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    private const int HourlyJob = 5301;
    private const int NewPhotoJob = 5302;
    private const string TokenReused = "The device is logged out"; // the end of both warnings of the server about a refresh token that comes again

    private bool _automatic;
    private int _photosSent; // different files that the phone has backed up: the server must have seen exactly as many upload starts

    /// <summary>Runs check 5.3 Part A.</summary>
    public static Task RunAutomaticAsync(CheckRun run, CancellationToken cancellationToken) =>
        Emulator.IsEmulator(run.Device ?? "")
            ? new PhoneBackupAccessCheck { _automatic = true }.RunAsync(run, null, cancellationToken)
            : throw new VisualCheckException("Check 5.3 Part A runs on the emulator only (--device emulator-5554): it restarts the phone.");

    [GeneratedRegex(@"JOB #u0a\d+/(?<id>530\d):")]
    private static partial Regex PlannedJobPattern();

    /// <summary>The ids of the app's jobs that Android has planned, from <c>dumpsys jobscheduler com.suhel.photos</c>.</summary>
    internal static IReadOnlyList<int> PlannedJobs(string dumpsysJobScheduler) =>
        [.. PlannedJobPattern().Matches(dumpsysJobScheduler).Select(m => int.Parse(m.Groups["id"].Value, CultureInfo.InvariantCulture)).Distinct().Order()];

    /// <summary>What the jobs wrote to the phone's log, in order: "ran: Complete", "did not run: ServerOff", ...</summary>
    internal static IReadOnlyList<string> JobOutcomes(string logcat, int jobId) =>
        [.. logcat.Split('\n')
            .Select(line => (Line: line, At: line.IndexOf($"automatic backup {jobId.ToString(CultureInfo.InvariantCulture)}: ", StringComparison.Ordinal)))
            .Where(found => found.At >= 0)
            .Select(found => found.Line[(found.At + 23)..].Trim())];

    private async Task PrepareAutomaticServerAsync()
    {
        _httpPort = PublishedServer.FindFreePort();
        _httpsPort = PublishedServer.FindFreePort();
        _proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = _httpPort };
        _proxy.Start();
        _copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck53);
        _server = await StartAutomaticServerAsync();
        using var http = new HttpClient { BaseAddress = _server.Address };
        _serverAdmin = (await Accounts.CheckAccounts.SetUpAsync(http, _credentials, ServerName, _token)).Admin;
    }

    private Task<CopyServer> StartAutomaticServerAsync() =>
        CopyServer.StartAsync(
            _repoRoot, _copy!,
            ["--HttpsPort", _httpsPort.ToString(CultureInfo.InvariantCulture), "--PairingAddresses:0", $"http://{PhoneAddress}", "--Auth:AccessTokenMinutes", "1"],
            _token, port: _httpPort);

    private async Task AutomaticStepsAsync()
    {
        var run = _run;

        // PL_CHECK_53_PARTS=A or B runs one part (Part A alone takes about 30 minutes).
        var parts = (Environment.GetEnvironmentVariable("PL_CHECK_53_PARTS") ?? "A,B").ToUpperInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await StepGuardAsync("5.3", NewPhoneAsync);
        if (parts.Contains("A"))
        {
            await PartAAutomaticAsync();
        }

        if (parts.Contains("B"))
        {
            await StepGuardAsync("5.3 B", ReminderStepsAsync);
        }
    }

    private async Task PartAAutomaticAsync()
    {
        var run = _run;
        await StepGuardAsync("5.3 A", async () =>
        {
            // PL_CHECK_53_STEPS=J3,J8 runs only those steps (for hunting a failure; not a formal run).
            var only = (Environment.GetEnvironmentVariable("PL_CHECK_53_STEPS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var (name, step) in new (string, Func<Task>)[]
            {
                ("J3", JobBacksUpAsync),
                ("J4", QuietJobsAsync),
                ("J6", BesideBackupNowAsync),
                ("J7", BigFileOverSeveralJobsAsync),
                ("J8", SleepingPhoneAsync),
                ("J9", NewPhotoJobByItselfAsync),
                ("J10", UpdatedAppAsync),
                ("J11", RestartedPhoneAsync),
                ("J12", SwitchedOffAsync),
            })
            {
                if (only.Length == 0 || only.Contains(name))
                {
                    await step();
                }
            }

            if (only.Length > 0)
            {
                run.Note("NOT a formal run: only some steps were asked for (PL_CHECK_53_STEPS)");
            }

            var starts = CountRequests("POST", "/api/v1/uploads");
            var different = ServerFingerprints().Count;
            run.Check(starts == _photosSent && starts == different && !AllLines().Any(line => line.Contains("already has this file", StringComparison.Ordinal)),
                $"J12 {_photosSent} files, {starts} upload starts, {different} different files on the server: nothing was sent twice");
            run.Check(!AllLines().Any(line => line.Contains(TokenReused, StringComparison.OrdinalIgnoreCase)), "J12 no refresh token came twice: no login renewal was cut");
            run.Check(CountRequests("POST", "/api/v1/auth/refresh") > 3, $"J12 the login was renewed {CountRequests("POST", "/api/v1/auth/refresh")} times by the jobs");
            AssertNoPlainRequest("J12");
        });
    }

    // ---- J1, J2: a new phone ----
    private async Task NewPhoneAsync()
    {
        var run = _run;
        await GivePermissionsAsync();
        await _adb.RunAsync(["logcat", "-c"], _token);

        // A run that was cut off leaves its own test pictures on the emulator.
        foreach (var left in (await QuietShellAsync($"ls {ChoiceCameraFolder}")).Split('\n').Select(name => name.Trim()).Where(name => name.StartsWith("PL53-", StringComparison.Ordinal)))
        {
            run.Note($"removed a test picture of an earlier run: {left}");
            await _adb.RunAsync(["shell", $"rm -f {ChoiceCameraFolder}/{left}"], _token);
            await TellAndroidAsync($"{ChoiceCameraFolder}/{left}", _token);
        }

        await _app.OpenFromLauncherAsync(_token);
        await WaitProcessAsync();
        using (var api = new PairingApi(_server!.Address, _credentials))
        {
            var link = (await api.MakeCodeAsync(_token)).PairingLink;
            var answer = await BackupCommandAsync($"pair {link}", quiet: true); // never printed: it holds the code
            run.Check(answer.StartsWith("pair=Paired", StringComparison.Ordinal), $"J1 the phone is logged in with a QR code that holds the server's key ({answer.Split(' ')[0]})");
        }

        _proxy!.ClearRecording();
        var auto = await BackupCommandAsync("auto");
        run.Check(auto == "auto=True jobs=hourly:wifi,new-photo:wifi", "J1 a new install: automatic backup is on, and both jobs are planned (Wi-Fi only)");

        await PushNewAsync("PL53-1.jpg", 801);
        var outcome = await RunJobAsync("J1");
        run.Check(outcome == "did not run: NoFirstBackup" && ServerFingerprints().Count == 0, $"J1 before the first \"Backup now\" nothing is sent ({outcome})");

        await BackupByHandAsync();
        run.Check(ServerFingerprints().Count == 1, $"J2 the first backup by hand is done ({ServerFingerprints().Count} file on the server)");
        await ClearEndedNotificationAsync();
    }

    // ---- J3: the app is closed ----
    private async Task JobBacksUpAsync()
    {
        var run = _run;
        await CloseAppAsync("J3");
        var photo = await PushNewAsync("PL53-2.jpg", 802);
        var outcome = await RunJobAsync("J3");
        run.Check(outcome == "ran: Complete", $"J3 the job starts the closed app and backs up ({outcome})");
        CheckServerHas("J3", photo);
        await CheckNoNotificationAsync("J3 no notification");
        await AssertNothingHeldAsync("J3");
        AssertNoPlainRequest("J3");
    }

    // ---- J4, J5: quiet ----
    private async Task QuietJobsAsync()
    {
        var run = _run;
        await CloseAppAsync("J4");
        var before = _server!.ReadLog();
        var outcome = await RunJobAsync("J4");
        var asked = BackupCheckRules.Requests(CopyServer.LinesAfter(before, _server.ReadLog())).Count;
        run.Check(outcome == "did not run: NothingWaiting" && asked == 0, $"J4 nothing new: {asked} requests ({outcome})");

        var photo = await PushNewAsync("PL53-3.jpg", 803);
        await StopServerAsync();
        outcome = await RunJobAsync("J5");
        run.Check(outcome == "did not run: ServerOff", $"J5 the server is off: the job ends ({outcome})");
        await CheckNoNotificationAsync("J5 and says nothing");
        await AssertNothingHeldAsync("J5");
        _server = await StartAutomaticServerAsync();
        outcome = await RunJobAsync("J5");
        run.Check(outcome == "ran: Complete", $"J5 the server is back: the next job backs up ({outcome})");
        CheckServerHas("J5", photo);
    }

    // ---- J6: a job while "Backup now" runs ----
    private async Task BesideBackupNowAsync()
    {
        var run = _run;
        var big = await PushNewAsync("PL53-4.jpg", 804, megabytes: 300);
        await _app.OpenFromLauncherAsync(_token);
        await WaitCanStartAsync();
        run.Check(await BackupCommandAsync("start") == "started", "J6 \"Backup now\" starts");
        var outcome = await RunJobAsync("J6");
        run.Check(outcome == "did not run: AlreadyRunning", $"J6 a job during \"Backup now\" does nothing ({outcome})");
        run.Check(await WaitStatusAsync(s => s.IsIdle, TimeSpan.FromMinutes(5)) is { LastKind: "Complete" }, "J6 \"Backup now\" goes on to its end");
        CheckServerHas("J6", big);
        await ClearEndedNotificationAsync();
    }

    // ---- J7: 1 GB, and Android stops the job twice ----
    private async Task BigFileOverSeveralJobsAsync()
    {
        var run = _run;
        var big = await PushNewAsync("PL53-5.jpg", 805, megabytes: 1024);
        await CloseAppAsync("J7");
        var starts = CountRequests("POST", "/api/v1/uploads");
        for (var stop = 1; stop <= 2; stop++)
        {
            var pieces = CountPieces();
            var lines = (await OutcomesAsync(HourlyJob)).Count;
            await StartJobAsync(HourlyJob);
            var sending = await UntilAsync(() => Task.FromResult(CountPieces() >= pieces + 2), TimeSpan.FromMinutes(4));
            await _adb.RunAsync(["shell", "cmd", "jobscheduler", "timeout", PhoneApp.PackageId, HourlyJob.ToString(CultureInfo.InvariantCulture)], _token);
            var outcome = await WaitOutcomeAsync(HourlyJob, lines, TimeSpan.FromSeconds(60));
            run.Check(sending && outcome == "ran: TimeIsUp", $"J7 job {stop}: Android stops it in the middle of 1 GB, it ends cleanly and does not say \"complete\" ({outcome})");
            await AssertNothingHeldAsync($"J7 job {stop}");
        }

        var last = await RunJobAsync("J7", TimeSpan.FromMinutes(9));
        run.Check(last == "ran: Complete", $"J7 the next job goes on to the end ({last})");
        run.Check(CountRequests("POST", "/api/v1/uploads") == starts + 1, "J7 it was one upload, that went on each time");
        CheckServerHas("J7", big);
        await DropCameraFileAsync(big);
    }

    // ---- J8: Doze and the "restricted" bucket ----
    private async Task SleepingPhoneAsync()
    {
        var run = _run;
        var photo = await PushNewAsync("PL53-6.jpg", 806);
        await CloseAppAsync("J8");
        _touchedDoze = true;
        await _adb.RunAsync(["shell", "dumpsys", "deviceidle", "force-idle"], _token);
        var lines = (await OutcomesAsync(HourlyJob)).Count;
        await StartJobAsync(HourlyJob);
        var asleep = await WaitOutcomeAsync(HourlyJob, lines, TimeSpan.FromSeconds(40));
        run.Note($"J8 in Doze the job did this: {asleep}");
        await _adb.RunAsync(["shell", "dumpsys", "deviceidle", "unforce"], _token);
        _touchedDoze = false;
        run.Check(asleep != "ran: Complete" || ServerFingerprints().Contains(photo.Sha), "J8 in Doze it never says \"complete\" without the photo on the server");
        await UntilAsync(async () => ServerFingerprints().Contains(photo.Sha) || await RunJobAsync("J8") == "ran: Complete", TimeSpan.FromMinutes(2));
        CheckServerHas("J8 after Doze", photo);

        var bucket = _api >= 30 ? "restricted" : "rare";
        await CloseAppAsync("J8");
        await _adb.RunAsync(["shell", "am", "set-standby-bucket", PhoneApp.PackageId, bucket], _token);
        var newPhotoLines = (await OutcomesAsync(NewPhotoJob)).Count;
        var second = await PushNewAsync("PL53-7.jpg", 807);
        string outcome;
        if (_api >= 30)
        {
            outcome = await RunJobAsync("J8");
        }
        else
        {
            // Android 10 gives a "rare" app the network only for a job that Android starts by its own rules, not for one that is forced. Such an app
            // waits for its turn (hours): "heartbeat" is Android's own test command that lets this time pass.
            await UntilAsync(async () =>
            {
                await QuietShellAsync("cmd jobscheduler heartbeat 100");
                await Task.Delay(TimeSpan.FromSeconds(15), _token);
                return (await OutcomesAsync(NewPhotoJob)).Count > newPhotoLines;
            }, TimeSpan.FromMinutes(12));
            outcome = await WaitOutcomeAsync(NewPhotoJob, newPhotoLines, TimeSpan.FromSeconds(5));
            run.Note($"J8 the new photo job, started by Android itself: {outcome}");
        }

        await _adb.RunAsync(["shell", "am", "set-standby-bucket", PhoneApp.PackageId, "active"], _token);
        run.Check(outcome == "ran: Complete", $"J8 an app in Android's \"{bucket}\" bucket: a job that starts still backs up ({outcome})");
        CheckServerHas("J8", second);
    }

    // ---- J9: Android starts the new photo job by itself ----
    private async Task NewPhotoJobByItselfAsync()
    {
        var run = _run;
        await CloseAppAsync("J9");
        var lines = (await OutcomesAsync(NewPhotoJob)).Count;
        var photo = await PushNewAsync("PL53-8.jpg", 808);
        var begin = DateTime.UtcNow;
        var outcome = await WaitOutcomeAsync(NewPhotoJob, lines, TimeSpan.FromMinutes(12));
        run.Check(outcome is "ran: Complete" or "did not run: NothingWaiting", $"J9 nobody starts a job: a new photo wakes the app by itself after {(DateTime.UtcNow - begin).TotalMinutes:0.0} minutes ({outcome})");
        CheckServerHas("J9", photo);
        await Task.Delay(2000, _token);
        run.Check((await PlannedAsync()).SequenceEqual([HourlyJob, NewPhotoJob]), "J9 both jobs are planned again afterwards");
    }

    // ---- J10: the app is updated ----
    private async Task UpdatedAppAsync()
    {
        var run = _run;
        await CloseAppAsync("J10");
        var path = (await _adb.RunAsync(["shell", "pm", "path", PhoneApp.PackageId], _token)).Split('\n')[0].Trim().Replace("package:", "", StringComparison.Ordinal);
        const string copy = "/data/local/tmp/pl53.apk"; // the same app over itself: for Android that is an update
        await _adb.RunAsync(["shell", $"cp {path} {copy} && pm install -r {copy}; rm -f {copy}"], _token);
        run.Check(await UntilAsync(async () => (await PlannedAsync()).SequenceEqual([HourlyJob, NewPhotoJob]), TimeSpan.FromSeconds(60)), "J10 after an app update both jobs are planned, without opening the app");
        var photo = await PushNewAsync("PL53-9.jpg", 809);
        var outcome = await RunJobAsync("J10");
        run.Check(outcome == "ran: Complete", $"J10 and they back up, still logged in ({outcome})");
        CheckServerHas("J10", photo);
    }

    // ---- J11: the phone is restarted ----
    private async Task RestartedPhoneAsync()
    {
        var run = _run;
        await _adb.RunAsync(["reboot"], _token);
        await Task.Delay(TimeSpan.FromSeconds(10), _token);
        await _adb.RunAsync(["wait-for-device"], _token);
        var up = await UntilAsync(async () => (await QuietShellAsync("getprop sys.boot_completed")).Trim() == "1", TimeSpan.FromMinutes(5));
        run.Check(up, "J11 the phone has restarted");
        run.Check(await UntilAsync(async () => PlannedJobs(await QuietShellAsync($"dumpsys jobscheduler {PhoneApp.PackageId}")).SequenceEqual([HourlyJob, NewPhotoJob]), TimeSpan.FromMinutes(4)), "J11 both jobs are planned, without opening the app");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, _token);
        run.Note($"J11 the app's bucket after the restart: {(await QuietShellAsync($"am get-standby-bucket {PhoneApp.PackageId}")).Trim()} (a person who uses the phone: 10)");
        await _adb.RunAsync(["shell", "am", "set-standby-bucket", PhoneApp.PackageId, "active"], _token);
        await UntilAsync(async () => (await QuietShellAsync("ping -c 1 -W 2 10.0.2.2")).Contains("1 received", StringComparison.Ordinal), TimeSpan.FromMinutes(1));
        var photo = await PushNewAsync("PL53-10.jpg", 810);
        var outcome = await RunJobAsync("J11");
        run.Check(outcome == "ran: Complete", $"J11 and they back up, still logged in ({outcome})");
        CheckServerHas("J11", photo);
    }

    // ---- J12: the settings ----
    private async Task SwitchedOffAsync()
    {
        var run = _run;
        await BackupCommandAsync("wifi-only off", quiet: true);
        run.Check(await BackupCommandAsync("auto") == "auto=True jobs=hourly:any,new-photo:any", "J12 \"Wi-Fi and mobile data\": the jobs are planned for any network");
        await BackupCommandAsync("wifi-only on", quiet: true);
        run.Check(await BackupCommandAsync("auto") == "auto=True jobs=hourly:wifi,new-photo:wifi", "J12 \"Wi-Fi only\": for Wi-Fi again");
        run.Check(await BackupCommandAsync("auto off") == "auto=False jobs=none" && (await PlannedAsync()).Count == 0, "J12 switched off: no job is left");
    }

    // =====================================================================================================================
    // helpers
    // =====================================================================================================================

    /// <summary>A new test picture in the phone's camera folder, with <paramref name="megabytes"/> behind its end.</summary>
    private async Task<TestFile> PushNewAsync(string name, int seed, int megabytes = 0)
    {
        _photosSent++;
        if (megabytes == 0)
        {
            return await PushToCameraAsync(name, seed);
        }

        var file = MakeBigPicture(name, seed, megabytes);
        await _adb.RunAsync(["push", file.LocalPath, $"{ChoiceCameraFolder}/{name}"], _token);
        _cameraFiles.Add($"{ChoiceCameraFolder}/{name}");
        await TellAndroidAsync($"{ChoiceCameraFolder}/{name}", _token);
        await Task.Delay(3000, _token);
        return file;
    }

    private async Task DropCameraFileAsync(TestFile file)
    {
        await _adb.RunAsync(["shell", $"rm -f {ChoiceCameraFolder}/{file.Name}"], _token);
        await TellAndroidAsync($"{ChoiceCameraFolder}/{file.Name}", _token);
        File.Delete(file.LocalPath);
    }

    /// <summary>"Backup complete" of "Backup now" comes a moment after the end of the run: it is waited for, then cleared.</summary>
    private async Task ClearEndedNotificationAsync()
    {
        await UntilAsync(async () => await NotificationAsync(EndedNotificationId) is not null, TimeSpan.FromSeconds(10));
        await BackupCommandAsync("clear-notifications", quiet: true);
        await UntilAsync(async () => await NotificationAsync(EndedNotificationId) is null, TimeSpan.FromSeconds(5));
    }

    private async Task CheckNoNotificationAsync(string what)
    {
        var running = await NotificationAsync();
        var ended = await NotificationAsync(EndedNotificationId);
        foreach (var found in new[] { running, ended }.OfType<string>())
        {
            _run.Note("found: " + string.Join(" / ", found.Split('\n').Where(line => line.Contains("380", StringComparison.Ordinal)).Take(3).Select(line => line.Trim()[..Math.Min(150, line.Trim().Length)])));
        }

        _run.Check(running is null && ended is null, $"{what}{(running is null ? "" : " (the running one is there)")}{(ended is null ? "" : " (the ended one is there)")}");
    }

    private async Task WaitCanStartAsync() =>
        await UntilAsync(async () => await BackupCommandAsync("why-not", quiet: true) == "can start", TimeSpan.FromSeconds(60));

    private async Task BackupByHandAsync()
    {
        await _app.OpenFromLauncherAsync(_token);
        await WaitCanStartAsync();
        _run.Check(await BackupCommandAsync("start") == "started", "\"Backup now\" starts");
        await Task.Delay(1000, _token);
        _run.Check(await WaitStatusAsync(s => s.IsIdle, TimeSpan.FromMinutes(3)) is { LastKind: "Complete" }, "\"Backup now\" ends with everything backed up");
    }

    /// <summary>The app is closed the way Android does it: off the screen, then its process ends. (A "force stop" would also remove its jobs.)</summary>
    private async Task CloseAppAsync(string label)
    {
        await _app.PressHomeAsync(_token);
        var closed = await UntilAsync(async () =>
        {
            await _adb.RunAsync(["shell", "am", "kill", PhoneApp.PackageId], _token);
            await Task.Delay(1000, _token);
            return !await ProcessAliveAsync();
        }, TimeSpan.FromSeconds(60));
        _run.Check(closed, $"{label} the app is closed (no process)");
    }

    private Task StartJobAsync(int job) =>
        _adb.RunAsync(["shell", $"cmd jobscheduler run -f {PhoneApp.PackageId} {job.ToString(CultureInfo.InvariantCulture)}"], _token);

    private async Task<string> RunJobAsync(string label, TimeSpan? limit = null)
    {
        var lines = (await OutcomesAsync(HourlyJob)).Count;
        await StartJobAsync(HourlyJob);
        var outcome = await WaitOutcomeAsync(HourlyJob, lines, limit ?? TimeSpan.FromSeconds(90));
        _run.Note($"{label} the hourly job, started early: {outcome}");
        return outcome;
    }

    private async Task<IReadOnlyList<string>> OutcomesAsync(int job) => JobOutcomes(await QuietShellAsync("logcat -d -v brief -s PhotoLibrary:I"), job);

    private async Task<string> WaitOutcomeAsync(int job, int linesBefore, TimeSpan limit)
    {
        IReadOnlyList<string> now = [];
        await UntilAsync(async () => (now = await OutcomesAsync(job)).Count > linesBefore, limit);
        return now.Count > linesBefore ? now[linesBefore] : "nothing in time";
    }

    private async Task<IReadOnlyList<int>> PlannedAsync() => PlannedJobs(await QuietShellAsync($"dumpsys jobscheduler {PhoneApp.PackageId}"));

    private int CountPieces() => BackupCheckRules.Requests(AllLines()).Count(request => request.Method == "PATCH");

    /// <summary>A phone command that may fail while the phone restarts: then the answer is empty.</summary>
    private async Task<string> QuietShellAsync(string command)
    {
        try
        {
            return await _adb.RunAsync(["shell", command], _token);
        }
        catch (VisualCheckException)
        {
            return "";
        }
    }
}
