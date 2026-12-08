using System.Diagnostics;
using System.Text;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Android's "adb" program (in %ANDROID_HOME%\platform-tools): finds it, finds the one connected phone, and runs it.
/// It always runs adb with an argument list, never through a shell.
/// </summary>
public sealed class Adb
{
    private readonly string _adbFile;

    private Adb(string adbFile, string serial)
    {
        _adbFile = adbFile;
        Serial = serial;
    }

    /// <summary>The serial number of the phone every command is sent to.</summary>
    public string Serial { get; }

    /// <summary>The adb file inside the Android SDK folder. <paramref name="androidHome"/> is the ANDROID_HOME variable.</summary>
    public static string FindAdbFile(string? androidHome)
    {
        if (string.IsNullOrWhiteSpace(androidHome))
        {
            throw new VisualCheckException(
                "The variable ANDROID_HOME is not set. Set it to the Android SDK folder (it contains platform-tools\adb.exe) and start the program again.");
        }

        var file = Path.Combine(androidHome.Trim().Trim('"'), "platform-tools", OperatingSystem.IsWindows() ? "adb.exe" : "adb");
        return File.Exists(file)
            ? file
            : throw new VisualCheckException($"adb was not found at '{file}'. Is ANDROID_HOME the Android SDK folder with platform-tools?");
    }

    /// <summary>
    /// Reads the answer of "adb devices". Without <paramref name="wanted"/> it gives the serial of the ONE connected phone or
    /// emulator, or says in plain words what is wrong: the check never guesses between two devices. With <paramref name="wanted"/>
    /// (the serial named with --device or PL_DEVICE) the other connected devices are ignored and only that one counts.
    /// </summary>
    public static bool TryPickPhone(string adbDevicesOutput, out string serial, out string error, string? wanted = null)
    {
        serial = "";
        var phones = new List<(string Serial, string State)>();
        foreach (var line in adbDevicesOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // "List of devices attached" is the title; "* daemon started ..." is adb talking about itself.
            if (line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*'))
            {
                continue;
            }

            var parts = line.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                phones.Add((parts[0], parts[1]));
            }
        }

        if (!string.IsNullOrWhiteSpace(wanted))
        {
            wanted = wanted.Trim();
            var named = phones.Where(phone => phone.Serial == wanted).ToList();
            if (named.Count == 0)
            {
                error = phones.Count == 0
                    ? $"The device \"{wanted}\" is not connected (no device is connected at all)."
                    : $"The device \"{wanted}\" is not connected. Connected: {string.Join(", ", phones.Select(phone => phone.Serial))}.";
                return false;
            }

            return TryAcceptState(named[0].Serial, named[0].State, out serial, out error);
        }

        if (phones.Count == 0)
        {
            error = "No phone is connected. Connect the phone with the USB cable and turn on USB debugging (or start the emulator: --check emulator-start).";
            return false;
        }

        if (phones.Count > 1)
        {
            error = $"{phones.Count} phones or emulators are connected ({string.Join(", ", phones.Select(phone => phone.Serial))}). "
                + "Name the one to use with --device <serial> (or the variable PL_DEVICE): the check never guesses.";
            return false;
        }

        return TryAcceptState(phones[0].Serial, phones[0].State, out serial, out error);
    }

    private static bool TryAcceptState(string onlySerial, string state, out string serial, out string error)
    {
        serial = "";
        switch (state)
        {
            case "device":
                serial = onlySerial;
                error = "";
                return true;
            case "unauthorized":
                error = "The phone has not allowed this computer. Unlock the phone and tap \"Allow\" in the USB debugging question.";
                return false;
            case "offline":
                error = "The phone is \"offline\". Unplug the cable, plug it in again, and unlock the phone.";
                return false;
            default:
                error = $"The phone is in the state \"{state}\", not \"device\". Unlock it and plug the cable in again.";
                return false;
        }
    }

    /// <summary>
    /// Finds adb and the device. <paramref name="device"/> is the serial named with --device or PL_DEVICE (null: there must be
    /// exactly one device). Throws a <see cref="VisualCheckException"/> that says what to do if it cannot.
    /// </summary>
    public static async Task<Adb> ConnectAsync(string? androidHome, string? device, CancellationToken cancellationToken)
    {
        var adbFile = FindAdbFile(androidHome);
        var (_, devices) = await RunAsync(adbFile, ["devices"], cancellationToken);
        return TryPickPhone(devices, out var serial, out var error, device)
            ? new Adb(adbFile, serial)
            : throw new VisualCheckException(error);
    }

    /// <summary>Runs adb without choosing a device (for "adb devices" and similar) and gives the text it printed.</summary>
    public static async Task<string> RunUnboundAsync(string? androidHome, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var (exitCode, text) = await RunAsync(FindAdbFile(androidHome), arguments, cancellationToken);
        return exitCode == 0 ? text : throw new VisualCheckException($"adb {string.Join(' ', arguments)} failed: {text.Trim()}");
    }

    /// <summary>Runs "adb -s serial ...args" and gives the text it printed.</summary>
    public async Task<string> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var (exitCode, text) = await RunAsync(_adbFile, ["-s", Serial, .. arguments], cancellationToken);
        return exitCode == 0 ? text : throw new VisualCheckException($"adb {string.Join(' ', arguments)} failed: {text.Trim()}");
    }

    /// <summary>Runs adb and gives the raw bytes it printed (a screenshot).</summary>
    public async Task<byte[]> RunBytesAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        using var process = Start(_adbFile, ["-s", Serial, .. arguments]);
        using var bytes = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(bytes, cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode == 0
            ? bytes.ToArray()
            : throw new VisualCheckException($"adb {string.Join(' ', arguments)} failed with exit code {process.ExitCode}.");
    }

    /// <summary>A picture of the whole phone screen ("screencap"), as PNG bytes.</summary>
    public Task<byte[]> ScreenshotAsync(CancellationToken cancellationToken) =>
        RunBytesAsync(["exec-out", "screencap", "-p"], cancellationToken);

    private static async Task<(int ExitCode, string Text)> RunAsync(string adbFile, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        using var process = Start(adbFile, arguments);
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var text = await output;
        return (process.ExitCode, process.ExitCode == 0 ? text : text + await error);
    }

    private static Process Start(string adbFile, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(adbFile)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return Process.Start(info) ?? throw new VisualCheckException($"Could not start {adbFile}.");
    }
}
