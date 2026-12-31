using System.Diagnostics;
using System.Globalization;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// The Android emulator as a second test device (task 3.Ra): the virtual phone <see cref="AvdName"/> (Android 16, a Pixel 9
/// screen). Starts it (Quick Boot from a saved snapshot, a cold boot when there is none or it fails) and waits until Android has fully started, or stops it again.
/// The pure parts (reading adb's text, the command line) are tested without an emulator.
/// </summary>
public static class Emulator
{
    /// <summary>The Android 16 virtual phone (the default). Its disk is in the folder ANDROID_AVD_HOME.</summary>
    public const string DefaultAvdName = "PL_Pixel9_API36";

    /// <summary>The Android 10 virtual phone (task 3.8b): start it with the variable <c>PL_EMULATOR_AVD=PL_Pixel5_API29</c>.</summary>
    public const string Android10AvdName = "PL_Pixel5_API29";

    /// <summary>The virtual phone to use: the variable <c>PL_EMULATOR_AVD</c> when set, else the Android 16 one. Only one emulator runs at a time.</summary>
    public static string AvdName => ChooseAvd(Environment.GetEnvironmentVariable("PL_EMULATOR_AVD"));

    public static string ChooseAvd(string? fromVariable) => string.IsNullOrWhiteSpace(fromVariable) ? DefaultAvdName : fromVariable.Trim();

    /// <summary>
    /// The address of THIS computer as the emulator sees it (Android emulator's fixed alias). The emulator is on its own
    /// virtual network, so the computer's Wi-Fi address (192.168.x.x) is not on it.
    /// </summary>
    public const string HostAddress = "10.0.2.2";

    /// <summary>True for an emulator serial ("emulator-5554"); a real phone's serial is a made-up string.</summary>
    public static bool IsEmulator(string serial) => serial.StartsWith("emulator-", StringComparison.Ordinal);

    /// <summary>
    /// Whether a speed limit (for example "the original is on the picture in under 1 second") counts as pass or fail on this device.
    /// True for a real phone. False for an emulator: it is much slower, so its time is only printed.
    /// </summary>
    public static bool IsTimeLimitJudged(string serial) => !IsEmulator(serial);

    /// <summary>
    /// Whether the NUMBER of animation frames (a slide or a spring-back drawn in at least 3 steps) counts as pass or fail. Like the time
    /// limits: true for a real phone, false for an emulator, whose frame times depend on the computer: there the number is only printed.
    /// What the animation DOES (it ends on the same item, at its rest place) is judged on every device.
    /// </summary>
    public static bool IsFrameCountJudged(string serial) => !IsEmulator(serial);

    /// <summary>The serials of the emulators in the answer of "adb devices" (they look like "emulator-5554"), with their state.</summary>
    public static IReadOnlyList<(string Serial, string State)> EmulatorsIn(string adbDevicesOutput)
    {
        var found = new List<(string, string)>();
        foreach (var line in adbDevicesOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].StartsWith("emulator-", StringComparison.Ordinal))
            {
                found.Add((parts[0], parts[1]));
            }
        }

        return found;
    }

    /// <summary>The virtual phone's name from the answer of "adb -s emulator-5554 emu avd name" ("PL_Pixel9_API36", then "OK").</summary>
    public static string? AvdNameFrom(string emuAvdNameOutput) =>
        emuAvdNameOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(line => line != "OK" && !line.StartsWith("KO", StringComparison.Ordinal));

    /// <summary>
    /// True when Android has finished starting: the answer of "getprop sys.boot_completed" is 1. (The device is listed by adb
    /// long before that, and its package manager does not answer yet.)
    /// </summary>
    public static bool BootCompleted(string bootCompletedProperty) => bootCompletedProperty.Trim() == "1";

    /// <summary>The name of the Quick Boot snapshot (the emulator's own default).</summary>
    public const string SnapshotName = "default_boot";

    /// <summary>
    /// The emulator's command line (task 3.Re). <b>Quick Boot:</b> without <paramref name="coldBoot"/> the emulator loads the snapshot
    /// <see cref="SnapshotName"/> when there is one (it starts in seconds); <c>-no-snapshot-save</c> means it NEVER writes a snapshot by itself at
    /// exit, so a snapshot of a hung or half-changed emulator can not become the next start: the check saves one itself, from a clean boot
    /// (<see cref="SaveSnapshotAsync"/>). With <paramref name="coldBoot"/> (<c>-no-snapshot-load</c>) it starts from nothing, which is the way out
    /// when a snapshot does not load. RAM (6 GB) and CPU cores (4) are in the virtual phone's own <c>config.ini</c>. The host GPU stays.
    /// Without a window it is faster to start and runs unattended.
    /// </summary>
    public static IReadOnlyList<string> Arguments(bool showWindow, bool coldBoot = false)
    {
        List<string> arguments = ["-avd", AvdName, "-no-snapshot-save", "-no-boot-anim", "-no-audio", "-gpu", Environment.GetEnvironmentVariable("PL_EMULATOR_GPU") is { Length: > 0 } gpu ? gpu : "host"];
        if (coldBoot)
        {
            arguments.Add("-no-snapshot-load");
        }

        if (!showWindow)
        {
            arguments.Add("-no-window");
        }

        return arguments;
    }

    /// <summary>
    /// The text after "cmd.exe": runs the emulator and writes everything it prints into the log file.
    /// The whole command is inside one more pair of quotes, which is what "cmd /c" needs when the program path has quotes too.
    /// </summary>
    public static string CmdArguments(string emulatorFile, string logFile, bool showWindow, bool coldBoot = false) =>
        $"/c \"\"{emulatorFile}\" {string.Join(' ', Arguments(showWindow, coldBoot))} > \"{logFile}\" 2>&1\"";

    /// <summary>True when the virtual phone has a saved Quick Boot snapshot (the folder <c>snapshots\default_boot</c> holds its files).</summary>
    public static bool SnapshotExists(string avdFolder) =>
        File.Exists(Path.Combine(avdFolder, AvdName + ".avd", "snapshots", SnapshotName, "snapshot.pb"));

    /// <summary>
    /// Whether to try the Quick Boot snapshot at all: only when one exists and nobody asked for a cold start (<c>PL_EMULATOR_COLD=1</c>).
    /// </summary>
    public static bool ShouldQuickBoot(bool snapshotExists, string? coldBootVariable, bool forceCold = false) =>
        !forceCold && snapshotExists && coldBootVariable != "1";

    /// <summary>
    /// Check 3.R always starts the emulator cold (gate 4.5a, owner's choice): after a Quick Boot, Android's own apps sometimes hang a minute
    /// later ("Digital Wellbeing isn't responding") and the question box covers the app. A real phone is never restarted.
    /// </summary>
    public static bool NeedsColdStartFor3R(string serial) => IsEmulator(serial);

    /// <summary>How long the WebView debug link may take right after a cold start (gate 4.5a: 20 s were not enough on a freshly booted emulator).</summary>
    public static readonly TimeSpan DebugLinkTimeoutAfterColdStart = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The time limit for the WebView debug link: what the step asked for (null = the usual 20 s), but at least
    /// <see cref="DebugLinkTimeoutAfterColdStart"/> when the emulator was started cold for this run.
    /// </summary>
    public static TimeSpan? DebugLinkLimit(bool afterColdStart, TimeSpan? asked) =>
        !afterColdStart ? asked
        : asked is { } given && given > DebugLinkTimeoutAfterColdStart ? given
        : DebugLinkTimeoutAfterColdStart;

    /// <summary>Stops the emulator if it runs and starts it again COLD (no snapshot). Gives the serial.</summary>
    public static async Task<string> RestartColdAsync(string? androidHome, string logFile, bool showWindow, Action<string> note, CancellationToken cancellationToken)
    {
        var stopped = await StopAsync(androidHome, cancellationToken);
        note(stopped is null ? "no emulator was running" : $"stopped {stopped} for a cold start");
        return await StartAsync(androidHome, logFile, showWindow, TimeSpan.FromMinutes(5), note, cancellationToken, forceCold: true);
    }

    /// <summary>
    /// A snapshot is saved only from a healthy emulator: Android has started, and no "isn't responding" box has the focus
    /// (<paramref name="dumpsysWindow"/> is the answer of <c>dumpsys window</c>).
    /// </summary>
    public static bool HealthyEnoughForSnapshot(string bootCompletedProperty, string dumpsysWindow) =>
        BootCompleted(bootCompletedProperty) && SystemDialogs.NotRespondingPackage(dumpsysWindow) is null;

    /// <summary>The emulator program inside the Android SDK folder (<paramref name="androidHome"/> is the ANDROID_HOME variable).</summary>
    public static string FindEmulatorFile(string? androidHome)
    {
        if (string.IsNullOrWhiteSpace(androidHome))
        {
            throw new VisualCheckException("The variable ANDROID_HOME is not set.");
        }

        var file = Path.Combine(androidHome.Trim().Trim('"'), "emulator", OperatingSystem.IsWindows() ? "emulator.exe" : "emulator");
        return File.Exists(file)
            ? file
            : throw new VisualCheckException($"The emulator was not found at '{file}'. Install it: sdkmanager \"emulator\" (task 3.Ra in docs/tasks/3.R-every-screen.md).");
    }

    /// <summary>
    /// Starts the virtual phone and waits until Android is ready. If it already runs, says so and gives its serial.
    /// The emulator keeps running after the check ends (stop it with <c>--check emulator-stop</c>).
    /// </summary>
    /// <returns>The serial of the running emulator, for example "emulator-5554".</returns>
    public static async Task<string> StartAsync(string? androidHome, string logFile, bool showWindow, TimeSpan timeout, Action<string> note, CancellationToken cancellationToken, bool forceCold = false)
    {
        var already = await FindRunningAsync(androidHome, cancellationToken);
        if (already is not null)
        {
            note($"The virtual phone {AvdName} already runs as {already}.");
            await WaitUntilBootedAsync(androidHome, already, timeout, cancellationToken);
            return already;
        }

        // An emulator that was just stopped can still be shutting down (adb no longer lists it): wait for it to be gone.
        for (var waited = 0; EmulatorProgramsRunning(); waited++)
        {
            if (waited >= 60)
            {
                throw new VisualCheckException("An emulator program is still running although adb does not list a device. Close it (Task Manager: emulator.exe, qemu-system-x86_64*) and try again.");
            }

            await Task.Delay(1000, cancellationToken);
        }

        var emulatorFile = FindEmulatorFile(androidHome);
        var avdFolder = Environment.GetEnvironmentVariable("ANDROID_AVD_HOME");
        if (string.IsNullOrWhiteSpace(avdFolder) || !Directory.Exists(Path.Combine(avdFolder, AvdName + ".avd")))
        {
            throw new VisualCheckException(
                $"The virtual phone {AvdName} was not found in ANDROID_AVD_HOME ('{avdFolder}'). Create it first (see task 3.Ra in docs/tasks/3.R-every-screen.md).");
        }

        var quick = ShouldQuickBoot(SnapshotExists(avdFolder), Environment.GetEnvironmentVariable("PL_EMULATOR_COLD"), forceCold);
        var total = Stopwatch.StartNew();
        string serial;
        if (quick)
        {
            // Quick Boot: the saved snapshot loads in seconds. If it does not (a snapshot that no longer fits, a hung start), the way out is a cold boot.
            try
            {
                serial = await LaunchAsync(androidHome, emulatorFile, logFile, showWindow, coldBoot: false, QuickBootTimeout, note, cancellationToken);
                note($"Quick Boot: the snapshot {SnapshotName} loaded, {serial} is ready {total.Elapsed.TotalSeconds:0} s after the start.");
                return serial;
            }
            catch (VisualCheckException ex)
            {
                note($"Quick Boot failed ({ex.Message.Split('\n')[0]}): starting cold instead.");
                await KillEverythingAsync(androidHome, cancellationToken);
            }
        }

        serial = await LaunchAsync(androidHome, emulatorFile, logFile, showWindow, coldBoot: true, timeout, note, cancellationToken);
        note($"{serial} is ready {total.Elapsed.TotalSeconds:0} s after the cold start.");
        await SaveSnapshotAsync(androidHome, serial, note, cancellationToken);
        return serial;
    }

    /// <summary>How long a Quick Boot may take before it counts as failed. A snapshot loads in seconds; a cold boot takes minutes.</summary>
    public static readonly TimeSpan QuickBootTimeout = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Saves the Quick Boot snapshot of a healthy emulator (just booted, nobody has changed anything): waits a little so that Android has settled,
    /// refuses to save while a "not responding" box is in front, and tells how long the save took. A failed save is only a note: the next
    /// start is then cold again.
    /// </summary>
    public static async Task SaveSnapshotAsync(string? androidHome, string serial, Action<string> note, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
        var healthy = HealthyEnoughForSnapshot(
            await Adb.RunUnboundAsync(androidHome, ["-s", serial, "shell", "getprop", "sys.boot_completed"], cancellationToken),
            await Adb.RunUnboundAsync(androidHome, ["-s", serial, "shell", "dumpsys", "window"], cancellationToken));
        if (!healthy)
        {
            note("The snapshot was NOT saved: Android is not healthy yet (a box says an app is not responding). The next start will be cold.");
            return;
        }

        var clock = Stopwatch.StartNew();
        try
        {
            var said = await Adb.RunUnboundAsync(androidHome, ["-s", serial, "emu", "avd", "snapshot", "save", SnapshotName], cancellationToken);
            note(said.Contains("KO", StringComparison.Ordinal)
                ? $"The snapshot was NOT saved: {said.Trim().Split('\n')[0]}"
                : $"Quick Boot snapshot {SnapshotName} saved in {clock.Elapsed.TotalSeconds:0} s: the next start loads it.");
        }
        catch (VisualCheckException ex)
        {
            note($"The snapshot was NOT saved: {ex.Message.Split('\n')[0]}");
        }
    }

    /// <summary>Stops the emulator whatever state it is in: first the polite way, then by closing its programs.</summary>
    private static async Task KillEverythingAsync(string? androidHome, CancellationToken cancellationToken)
    {
        try
        {
            await StopAsync(androidHome, cancellationToken);
        }
        catch (VisualCheckException)
        {
            // It did not answer (hung): close the programs.
        }

        foreach (var name in new[] { "emulator", "qemu-system-x86_64", "qemu-system-x86_64-headless" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Already gone.
                }
            }
        }

        for (var waited = 0; EmulatorProgramsRunning() && waited < 30; waited++)
        {
            await Task.Delay(1000, cancellationToken);
        }
    }

    /// <summary>Starts the emulator program once (quick or cold) and waits until Android has finished starting. Gives the serial.</summary>
    private static async Task<string> LaunchAsync(string? androidHome, string emulatorFile, string logFile, bool showWindow, bool coldBoot, TimeSpan timeout, Action<string> note, CancellationToken cancellationToken)
    {
        // Started through cmd, with its text going to a log file: the emulator must live on after this program ends, and a pipe
        // that nobody reads any more could stop it.
        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        var info = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            // Its own pipes: otherwise the emulator inherits THIS program's output handle, and whoever reads our output (a terminal, a script) waits until the emulator ends.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // One raw string (not ArgumentList): .NET would escape the quotes with backslashes, which cmd does not understand.
        info.Arguments = CmdArguments(emulatorFile, logFile, showWindow, coldBoot);
        var clock = Stopwatch.StartNew();
        using var launcher = Process.Start(info) ?? throw new VisualCheckException("Could not start the emulator.");
        launcher.StandardInput.Close(); // the emulator writes only to the log file, never to these pipes

        note($"Started {AvdName} ({(coldBoot ? "cold start" : "Quick Boot")}, {(showWindow ? "with" : "no")} window). Log: {logFile}");

        string? serial = null;
        while (clock.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            serial = await FindRunningAsync(androidHome, cancellationToken);
            if (serial is not null)
            {
                break;
            }

            if (launcher.HasExited)
            {
                // The emulator stopped by itself (no hardware acceleration, a wrong setting...): its log says why.
                throw new VisualCheckException($"The emulator stopped right after the start. Its log ({logFile}) ends with:{Environment.NewLine}{LogTail(logFile)}");
            }

            await Task.Delay(2000, cancellationToken);
        }

        if (serial is null)
        {
            throw new VisualCheckException($"The emulator did not show up in 'adb devices' within {timeout.TotalSeconds:0} s. See the log: {logFile}");
        }

        await WaitUntilBootedAsync(androidHome, serial, timeout - clock.Elapsed, cancellationToken);
        return serial;
    }

    private static string LogTail(string logFile) =>
        File.Exists(logFile) ? string.Join(Environment.NewLine, ReadLines(logFile).TakeLast(10)) : "(no log file)";

    // The emulator (through cmd) still has the log open, so open it with sharing.
    private static IEnumerable<string> ReadLines(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <summary>Stops the virtual phone (<c>adb emu kill</c>). Gives the serial that was stopped, or null if none runs.</summary>
    public static async Task<string?> StopAsync(string? androidHome, CancellationToken cancellationToken)
    {
        var serial = await FindRunningAsync(androidHome, cancellationToken);
        if (serial is null)
        {
            return null;
        }

        await Adb.RunUnboundAsync(androidHome, ["-s", serial, "emu", "kill"], cancellationToken);
        var stopAt = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (DateTime.UtcNow < stopAt)
        {
            // adb forgets the device at once, but the emulator takes up to 20 s more to shut down. Starting a new one before
            // that fails (the virtual phone is locked and the log file is still open), so wait for the programs themselves.
            if (await FindRunningAsync(androidHome, cancellationToken) is null && !EmulatorProgramsRunning())
            {
                return serial;
            }

            await Task.Delay(1000, cancellationToken);
        }

        throw new VisualCheckException($"{serial} did not stop within 90 s.");
    }

    /// <summary>True while the emulator program or its qemu engine still runs.</summary>
    private static bool EmulatorProgramsRunning() =>
        Process.GetProcessesByName("emulator").Length > 0
        || Process.GetProcessesByName("qemu-system-x86_64").Length > 0
        || Process.GetProcessesByName("qemu-system-x86_64-headless").Length > 0;

    /// <summary>The serial of the running emulator that is our virtual phone, or null.</summary>
    public static async Task<string?> FindRunningAsync(string? androidHome, CancellationToken cancellationToken)
    {
        var devices = await Adb.RunUnboundAsync(androidHome, ["devices"], cancellationToken);
        foreach (var (serial, state) in EmulatorsIn(devices))
        {
            if (state != "device")
            {
                // Still starting: it is ours only if it is our virtual phone, and it can not say yet. Count it as running.
                return serial;
            }

            var name = AvdNameFrom(await Adb.RunUnboundAsync(androidHome, ["-s", serial, "emu", "avd", "name"], cancellationToken));
            if (name == AvdName)
            {
                return serial;
            }
        }

        return null;
    }

    /// <summary>How long one adb command of the start may take. A hung emulator never answers "adb shell" (3.R, 2027-01-01: 30 minutes).</summary>
    public static readonly TimeSpan AdbAnswerLimit = TimeSpan.FromSeconds(20);

    /// <summary>One adb call with a time limit; no answer counts like any other adb failure.</summary>
    public static async Task<string> WithinAsync(Func<CancellationToken, Task<string>> run, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(limit);
        try
        {
            return await run(linked.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new VisualCheckException(string.Create(CultureInfo.InvariantCulture, $"adb did not answer within {limit.TotalSeconds:0} s"));
        }
    }

    private static async Task WaitUntilBootedAsync(string? androidHome, string serial, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var stopAt = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < stopAt)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var devices = await WithinAsync(token => Adb.RunUnboundAsync(androidHome, ["devices"], token), AdbAnswerLimit, cancellationToken);
                if (EmulatorsIn(devices).Any(emulator => emulator.Serial == serial && emulator.State == "device")
                    && BootCompleted(await WithinAsync(token => Adb.RunUnboundAsync(androidHome, ["-s", serial, "shell", "getprop", "sys.boot_completed"], token), AdbAnswerLimit, cancellationToken)))
                {
                    return;
                }
            }
            catch (VisualCheckException)
            {
                // adb says "device offline" or "device not found" for a moment while Android starts. Try again.
            }

            await Task.Delay(2000, cancellationToken);
        }

        throw new VisualCheckException(string.Create(CultureInfo.InvariantCulture, $"Android on {serial} did not finish starting within {timeout.TotalSeconds:0} s."));
    }
}
