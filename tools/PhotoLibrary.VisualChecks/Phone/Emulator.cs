using System.Diagnostics;
using System.Globalization;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// The Android emulator as a second test device (task 3.Ra): the virtual phone <see cref="AvdName"/> (Android 16, a Pixel 9
/// screen). Starts it cold (no saved snapshot) and waits until Android has fully started, or stops it again.
/// The pure parts (reading adb's text, the command line) are tested without an emulator.
/// </summary>
public static class Emulator
{
    /// <summary>The one virtual phone this project uses. Its disk is in the folder ANDROID_AVD_HOME (D:\Android\avd).</summary>
    public const string AvdName = "PL_Pixel9_API36";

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

    /// <summary>
    /// The emulator's command line. Cold start every time (<c>-no-snapshot</c>: no 3 GB snapshot is kept on the disk),
    /// 3 GB of RAM comes from the virtual phone's own settings. Without a window it is faster to start and runs unattended.
    /// </summary>
    public static IReadOnlyList<string> Arguments(bool showWindow)
    {
        List<string> arguments = ["-avd", AvdName, "-no-snapshot", "-no-boot-anim", "-no-audio", "-gpu", Environment.GetEnvironmentVariable("PL_EMULATOR_GPU") is { Length: > 0 } gpu ? gpu : "host"];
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
    public static string CmdArguments(string emulatorFile, string logFile, bool showWindow) =>
        $"/c \"\"{emulatorFile}\" {string.Join(' ', Arguments(showWindow))} > \"{logFile}\" 2>&1\"";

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
    public static async Task<string> StartAsync(string? androidHome, string logFile, bool showWindow, TimeSpan timeout, Action<string> note, CancellationToken cancellationToken)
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
        info.Arguments = CmdArguments(emulatorFile, logFile, showWindow);
        var clock = Stopwatch.StartNew();
        using var launcher = Process.Start(info) ?? throw new VisualCheckException("Could not start the emulator.");
        launcher.StandardInput.Close(); // the emulator writes only to the log file, never to these pipes

        note($"Started {AvdName} (cold start, {(showWindow ? "with" : "no")} window). Log: {logFile}");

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
        note($"{serial} is ready {clock.Elapsed.TotalSeconds:0} s after the start.");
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

    private static async Task WaitUntilBootedAsync(string? androidHome, string serial, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var stopAt = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < stopAt)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var devices = await Adb.RunUnboundAsync(androidHome, ["devices"], cancellationToken);
                if (EmulatorsIn(devices).Any(emulator => emulator.Serial == serial && emulator.State == "device")
                    && BootCompleted(await Adb.RunUnboundAsync(androidHome, ["-s", serial, "shell", "getprop", "sys.boot_completed"], cancellationToken)))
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
