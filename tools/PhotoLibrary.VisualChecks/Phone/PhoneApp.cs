using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>What Android says about the installed app (from "dumpsys package").</summary>
public sealed record PackageInfo(string VersionName, int MinSdk, int TargetSdk)
{
    /// <summary>Reads <c>versionName=</c>, <c>minSdk=</c> and <c>targetSdk=</c> from the output of "dumpsys package".</summary>
    public static PackageInfo Parse(string dumpsysPackageOutput)
    {
        var versionName = Regex.Match(dumpsysPackageOutput, @"versionName=(\S+)");
        var minSdk = Regex.Match(dumpsysPackageOutput, @"minSdk=(\d+)");
        var targetSdk = Regex.Match(dumpsysPackageOutput, @"targetSdk=(\d+)");
        if (!versionName.Success || !minSdk.Success || !targetSdk.Success)
        {
            throw new VisualCheckException("Android does not know the app (no versionName, minSdk or targetSdk in 'dumpsys package'). Was it installed?");
        }

        return new PackageInfo(
            versionName.Groups[1].Value,
            int.Parse(minSdk.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(targetSdk.Groups[1].Value, CultureInfo.InvariantCulture));
    }
}

/// <summary>The PhotoLibrary app on the phone: install, start, stop, and ask Android about it.</summary>
public sealed class PhoneApp(Adb adb)
{
    public const string PackageId = "com.suhel.photos";

    /// <summary>The fixed start screen name (see MainActivity.cs), so "am start" always finds it.</summary>
    public const string StartScreen = PackageId + "/.MainActivity";

    /// <summary>
    /// Builds and installs the app with "dotnet build -t:Install". A Debug build uses fast deployment, so the .apk alone
    /// is not a working app: never install it with "adb install". It installs on <paramref name="device"/> (the one chosen with --device, or the only one connected). Gives the last lines of the build output when it fails.
    /// </summary>
    /// <summary>
    /// The arguments of <c>dotnet build -t:Install</c> for one device. AdbTarget makes the Install target use this device even when a phone and an
    /// emulator are both connected. The RuntimeIdentifier is named too (task 3.Rd): without it the build packs the libraries for the ABI of the FIRST
    /// connected device (the phone: arm64), the emulator (x86_64) then got its fast-deployment files in a folder the app never reads, and the app
    /// aborted at start ("No assemblies found in .__override__/arm64-v8a").
    /// </summary>
    public static IReadOnlyList<string> InstallArguments(string serial, bool release = false) =>
    [
        "build", Path.Combine("src", "PhotoLibrary.Mobile"), "-t:Install", "-nologo", .. release ? new[] { "-c", "Release" } : [],
        $"-p:AdbTarget=-s {serial}",
        Emulator.IsEmulator(serial) ? "-p:RuntimeIdentifier=android-x64" : "-p:RuntimeIdentifier=android-arm64",
    ];

    /// <summary>
    /// The build's own note "the app is already on the device" (<c>upload.flag</c>, one per configuration and ABI; gate 4.5a). The Install
    /// target skips its upload step while this file is newer than the app, but the file lives on THIS computer and does not know the
    /// device: after an emulator start from its Quick Boot snapshot the device has the app of the day the snapshot was made (gate 4.5a:
    /// version code 1 of 2026-12-13, half its fast-deployment files missing), the upload was skipped and the app crashed at start.
    /// </summary>
    public static string UploadFlagPath(string repoRoot, string serial, bool release = false) =>
        Path.Combine(repoRoot, "src", "PhotoLibrary.Mobile", "obj", release ? "Release" : "Debug", "net10.0-android",
            Emulator.IsEmulator(serial) ? "android-x64" : "android-arm64", "upload.flag");

    public static async Task<(bool Ok, string Tail)> InstallAsync(string repoRoot, Adb device, CancellationToken cancellationToken, bool release = false)
    {
        // Always upload: the device may not have what this computer last sent it (see UploadFlagPath).
        // In a fresh checkout the folder is not there yet, and then there is nothing to delete.
        if (File.Exists(UploadFlagPath(repoRoot, device.Serial, release)))
        {
            File.Delete(UploadFlagPath(repoRoot, device.Serial, release));
        }

        // AdbTarget makes the Install target use this device even when a phone and an emulator are both connected.
        return await RunDotnetAsync(repoRoot, InstallArguments(device.Serial, release), cancellationToken);
    }

    /// <summary>Runs <c>dotnet</c> in the repository; gives its last 12 lines.</summary>
    public static async Task<(bool Ok, string Tail)> RunDotnetAsync(string repoRoot, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ?? throw new VisualCheckException("Could not start dotnet.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        var lines = (await output + await error).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (process.ExitCode == 0, string.Join(Environment.NewLine, lines.TakeLast(12)));
    }

    /// <summary>
    /// Starts the app like a tap on its launcher icon (action main, category launcher). A plain <c>am start -n</c> would make a task
    /// whose first intent is not the launcher one, and a later start from the launcher would then build a second MainActivity
    /// (a new page) on top of it instead of bringing the first one back.
    /// </summary>
    public Task StartAsync(CancellationToken cancellationToken) => OpenFromLauncherAsync(cancellationToken);

    /// <summary>
    /// Stops the app and waits until Android has finished closing its window (about half a second). A start in the middle of that closing can crash
    /// the new process inside Android itself, before any code of the app runs ("Activity client record must not be null ... TopResumedActivityChangeItem",
    /// Android 16, seen in task 5.4c: the check had started the app 178 ms after stopping it). When Android does not finish in 10 seconds the check goes on.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await adb.RunAsync(["shell", "am", "force-stop", PackageId], cancellationToken);
        var stopAt = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (IsWindowChanging(await adb.RunAsync(["shell", "dumpsys", "window"], cancellationToken)) && DateTime.UtcNow < stopAt)
        {
            await Task.Delay(100, cancellationToken);
        }
    }

    /// <summary>Android is in the middle of opening or closing a window (Android 14 and newer say so in <c>dumpsys window</c>; older ones never do).</summary>
    internal static bool IsWindowChanging(string dumpsysWindowOutput) =>
        dumpsysWindowOutput.Contains("reason=Transition ", StringComparison.Ordinal);

    /// <summary>
    /// Deletes the app's saved settings (server address, login tokens) so the next start is a first start. The app must be
    /// stopped first. It works because this is a Debug build ("run-as"). It does NOT use "pm clear", which would also
    /// remove the app's permissions and the WebView data.
    /// </summary>
    public async Task ClearSavedSettingsAsync(CancellationToken cancellationToken)
    {
        await adb.RunAsync(["shell", $"run-as {PackageId} sh -c 'rm -rf shared_prefs' || true"], cancellationToken);
        var left = await adb.RunAsync(["shell", $"run-as {PackageId} ls shared_prefs 2>/dev/null || true"], cancellationToken);
        if (!string.IsNullOrWhiteSpace(left))
        {
            throw new VisualCheckException("The app's saved settings could not be deleted (shared_prefs is not empty): " + left.Trim());
        }
    }

    /// <summary>
    /// Puts <paramref name="text"/> into the Debug app's scan file, so the next tap on "Scan QR code" "scans" it instead of opening the
    /// camera (no tool can show a picture to a real camera). It works for the Debug app only (<c>run-as</c>). The text is read back and must be
    /// exactly what was meant (a shell that changed it would make the check test the wrong thing).
    /// </summary>
    public async Task WriteScanFileAsync(string text, CancellationToken cancellationToken)
    {
        await adb.RunAsync(["shell", $"run-as {PackageId} sh -c '{PhoneInput.ScanFileScript(text)}'"], cancellationToken);
        var back = await adb.RunAsync(["shell", $"run-as {PackageId} cat files/{PhoneInput.ScanFileName}"], cancellationToken);
        if (back.TrimEnd('\r', '\n') != text)
        {
            throw new VisualCheckException("The scan file on the phone does not hold the text that was written (the phone's shell changed it).");
        }
    }

    /// <summary>Deletes the scan file (the app deletes it itself after a scan; this is for clean-up). No error when there is none.</summary>
    public Task DeleteScanFileAsync(CancellationToken cancellationToken) =>
        adb.RunAsync(["shell", $"run-as {PackageId} sh -c 'rm -f files/{PhoneInput.ScanFileName}; true'"], cancellationToken);

    /// <summary>Is the scan file there now? (A scan deletes it; a file that is still there was not used.)</summary>
    public async Task<bool> ScanFileExistsAsync(CancellationToken cancellationToken) =>
        (await adb.RunAsync(["shell", $"run-as {PackageId} sh -c 'ls files/{PhoneInput.ScanFileName} 2>/dev/null; true'"], cancellationToken)).Contains(PhoneInput.ScanFileName, StringComparison.Ordinal);

    /// <summary>The "stay awake while plugged in" setting of the phone (0 = off), so the check can put it back as it was.</summary>
    public async Task<string> StayAwakeSettingAsync(CancellationToken cancellationToken) =>
        (await adb.RunAsync(["shell", "settings", "get", "global", "stay_on_while_plugged_in"], cancellationToken)).Trim();

    /// <summary>
    /// Keeps the screen on while the USB cable is plugged in (a run can take minutes; a screen that goes off locks the phone,
    /// and the check cannot type a PIN). Pass the old value to <see cref="RestoreStayAwakeAsync"/> at the end.
    /// </summary>
    /// <remarks>
    /// Some phones (Oppo / ColorOS) do not let adb change this setting (WRITE_SECURE_SETTINGS) but the owner can switch "Stay awake" on in
    /// Developer options. So: when the phone already keeps the screen on over USB, nothing is changed (and <see cref="RestoreStayAwakeAsync"/>
    /// has nothing to put back); when it does not and the phone refuses the change, the run stops with a plain instruction.
    /// </remarks>
    public async Task KeepScreenOnWhilePluggedInAsync(CancellationToken cancellationToken)
    {
        if (PhoneInput.StayAwakeCoversUsb(await StayAwakeSettingAsync(cancellationToken)))
        {
            return;
        }

        try
        {
            await adb.RunAsync(["shell", "svc", "power", "stayon", "usb"], cancellationToken);
        }
        catch (VisualCheckException ex)
        {
            throw new VisualCheckException(
                "The phone does not let adb keep the screen on. On the phone: Settings > Developer options > turn on \"Stay awake\" (screen never sleeps while charging), then run the check again. " + ex.Message);
        }
    }

    /// <summary>Puts the "stay awake" setting back. Does nothing when it already has that value (it was never changed, or the phone does not allow changes).</summary>
    public async Task RestoreStayAwakeAsync(string oldValue, CancellationToken cancellationToken)
    {
        var wanted = int.TryParse(oldValue, out var number) ? number.ToString(CultureInfo.InvariantCulture) : "0";
        if (await StayAwakeSettingAsync(cancellationToken) == wanted)
        {
            return;
        }

        await adb.RunAsync(["shell", "settings", "put", "global", "stay_on_while_plugged_in", wanted], cancellationToken);
    }

    /// <summary>The phone's Do Not Disturb mode: 0 off, 1 priority only, 2 total silence, 3 alarms only.</summary>
    public async Task<string> DoNotDisturbModeAsync(CancellationToken cancellationToken) =>
        (await adb.RunAsync(["shell", "settings", "get", "global", "zen_mode"], cancellationToken)).Trim();

    /// <summary>
    /// Total silence for a long check: a notification that pops up at the top of the screen (a chat message, for example)
    /// would take a real finger tap meant for the app and open another app. Pass the old mode to
    /// <see cref="RestoreDoNotDisturbAsync"/> at the end.
    /// </summary>
    public async Task BlockNotificationsAsync(CancellationToken cancellationToken) => await SetDoNotDisturbAsync("2", cancellationToken);

    public Task RestoreDoNotDisturbAsync(string oldMode, CancellationToken cancellationToken) => SetDoNotDisturbAsync(oldMode, cancellationToken);

    /// <summary>
    /// Sets the zen mode (0 off, 1 priority, 2 none, 3 alarms). Android 11+ has <c>cmd notification set_dnd</c>; Android 10 does not know it
    /// (the emulator then allows the shell to write the setting itself).
    /// </summary>
    private async Task SetDoNotDisturbAsync(string zenMode, CancellationToken cancellationToken)
    {
        try
        {
            await adb.RunAsync(["shell", "cmd", "notification", "set_dnd", zenMode switch { "1" => "priority", "2" => "none", "3" => "alarms", _ => "off" }], cancellationToken);
        }
        catch (VisualCheckException ex) when (ex.Message.Contains("Unknown command", StringComparison.Ordinal))
        {
            await adb.RunAsync(["shell", "settings", "put", "global", "zen_mode", zenMode is "1" or "2" or "3" ? zenMode : "0"], cancellationToken);
        }
    }

    /// <summary>Uninstalls the app when it is installed (Android 10 answers DELETE_FAILED_INTERNAL_ERROR for an app that is not there).</summary>
    public async Task UninstallIfInstalledAsync(CancellationToken cancellationToken)
    {
        var packages = await adb.RunAsync(["shell", "pm", "list", "packages", PackageId], cancellationToken);
        if (packages.Contains($"package:{PackageId}", StringComparison.Ordinal))
        {
            await adb.RunAsync(["uninstall", PackageId], cancellationToken);
        }
    }

    /// <summary>Makes the phone's port lead to a port on this computer (over the USB cable). Replaces an older link for the same phone port.</summary>
    public async Task ReverseAsync(int phonePort, int pcPort, CancellationToken cancellationToken)
    {
        await RemoveReverseAsync(phonePort, cancellationToken);
        await adb.RunAsync(PhoneInput.ReverseArguments(phonePort, pcPort), cancellationToken);
    }

    /// <summary>Takes one link away. No error when there was none.</summary>
    public async Task RemoveReverseAsync(int phonePort, CancellationToken cancellationToken)
    {
        try
        {
            await adb.RunAsync(PhoneInput.RemoveReverseArguments(phonePort), cancellationToken);
        }
        catch (VisualCheckException)
        {
            // "listener not found": there was no link.
        }
    }

    /// <summary>Types with the phone's real keyboard (<c>input text</c>) into the field that has the focus.</summary>
    public Task TypeTextAsync(string text, CancellationToken cancellationToken) =>
        adb.RunAsync(["shell", "input", "text", PhoneInput.EscapeText(text)], cancellationToken);

    /// <summary>Presses keys, for example <c>KEYCODE_DEL</c>, one after the other.</summary>
    public Task PressKeysAsync(IEnumerable<string> keyCodes, CancellationToken cancellationToken) =>
        adb.RunAsync(["shell", "input", "keyevent", .. keyCodes], cancellationToken);

    public async Task<bool> KeyboardShownAsync(CancellationToken cancellationToken) =>
        PhoneInput.KeyboardShown(await adb.RunAsync(["shell", "dumpsys", "input_method"], cancellationToken));

    /// <summary>The package of the window in front (our app, or for example a password manager's "Save password?" sheet).</summary>
    public async Task<string?> FocusedPackageAsync(CancellationToken cancellationToken) =>
        PhoneInput.FocusedPackage(await adb.RunAsync(["shell", "dumpsys", "window"], cancellationToken));

    /// <summary>
    /// Every file the app keeps for itself (settings, files, databases), by relative name: read with "run-as", which works
    /// for a Debug build only. The bytes come back to this computer, so a password can be searched for here without ever
    /// being sent to the phone in a command.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, byte[]>> ReadAppFilesAsync(CancellationToken cancellationToken)
    {
        var list = await adb.RunAsync(
            ["shell", $"run-as {PackageId} sh -c 'find shared_prefs files databases no_backup -type f 2>/dev/null; true'"], cancellationToken);
        var files = new Dictionary<string, byte[]>();
        foreach (var name in list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (PhoneInput.IsDeploymentFile(name))
            {
                continue; // the Debug build's own program files, not data the app keeps
            }

            files[name] = await adb.RunBytesAsync(["exec-out", "run-as", PackageId, "cat", name], cancellationToken);
        }

        return files;
    }

    /// <summary>The process id of the running app, or null when it is not running.</summary>
    public async Task<int?> ProcessIdAsync(CancellationToken cancellationToken)
    {
        // "pidof" prints nothing and exits with 1 when the app does not run, so ask through "sh" and always get exit code 0.
        var text = await adb.RunAsync(["shell", $"pidof {PackageId} || true"], cancellationToken);
        return int.TryParse(text.Trim().Split(' ')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ? pid : null;
    }

    public async Task<PackageInfo> PackageInfoAsync(CancellationToken cancellationToken) =>
        PackageInfo.Parse(await adb.RunAsync(["shell", "dumpsys", "package", PackageId], cancellationToken));

    /// <summary>The Android version people see in Settings, for example "16".</summary>
    public async Task<string> AndroidVersionAsync(CancellationToken cancellationToken) =>
        (await adb.RunAsync(["shell", "getprop", "ro.build.version.release"], cancellationToken)).Trim();

    /// <summary>The Android API level, for example 33 for Android 13 (<c>ro.build.version.sdk</c>).</summary>
    public async Task<int> ApiLevelAsync(CancellationToken cancellationToken) =>
        int.TryParse((await adb.RunAsync(["shell", "getprop", "ro.build.version.sdk"], cancellationToken)).Trim(), CultureInfo.InvariantCulture, out var level)
            ? level
            : throw new VisualCheckException("The phone did not say its Android API level (getprop ro.build.version.sdk).");

    /// <summary>A real finger swipe in screen pixels (<c>adb shell input swipe</c>); see <see cref="PhoneInput.SwipeArguments"/>.</summary>
    public Task SwipeAsync(int fromX, int fromY, int toX, int toY, int durationMs, CancellationToken cancellationToken) =>
        adb.RunAsync(PhoneInput.SwipeArguments(fromX, fromY, toX, toY, durationMs), cancellationToken);

    /// <summary>
    /// Runs a script for Android's <c>uinput</c> tool (see <see cref="PhoneTouch"/>): two real fingers on a virtual touch screen. The
    /// script is pushed to the phone's temp folder and deleted when it is over. Returns when the fingers have lifted and the tool has quit.
    /// Throws a <see cref="VisualCheckException"/> with what <c>uinput</c> said when it cannot run (an Android older than 14, for example).
    /// </summary>
    public async Task RunTouchScriptAsync(string script, CancellationToken cancellationToken)
    {
        const string RemoteFile = "/data/local/tmp/photolibrary-check-touch.json";
        Directory.CreateDirectory(LocalFolders.Temp);
        var local = Path.Combine(LocalFolders.Temp, $"photolibrary-check-touch-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(local, script, cancellationToken);
        try
        {
            await adb.RunAsync(["push", local, RemoteFile], cancellationToken);
            var said = await adb.RunAsync(["shell", "uinput", RemoteFile], cancellationToken);
            if (said.Contains("Error", StringComparison.Ordinal) || said.Contains("Exception", StringComparison.Ordinal))
            {
                throw new VisualCheckException($"uinput could not run the touch script: {said.Trim()}");
            }
        }
        finally
        {
            File.Delete(local);
            try
            {
                await adb.RunAsync(["shell", "rm", "-f", RemoteFile], CancellationToken.None);
            }
            catch (VisualCheckException)
            {
                // The phone went away: nothing is left to delete.
            }
        }
    }

    /// <summary>The phone screen's size in pixels (<c>wm size</c>).</summary>
    public async Task<(int Width, int Height)> DisplaySizeAsync(CancellationToken cancellationToken) =>
        PhoneTouch.DisplaySize(await adb.RunAsync(["shell", "wm", "size"], cancellationToken))
            ?? throw new VisualCheckException("The phone did not say how big its screen is (adb shell wm size).");

    /// <summary>The app's total memory in KB (<c>dumpsys meminfo</c>), or null when it cannot be read.</summary>
    public async Task<long?> MemoryKbAsync(CancellationToken cancellationToken) =>
        PhoneTouch.TotalMemoryKb(await adb.RunAsync(["shell", "dumpsys", "meminfo", PackageId], cancellationToken));

    /// <summary>The phone's real Back key (key code 4), the same event the Back button sends.</summary>
    public Task PressBackAsync(CancellationToken cancellationToken) => adb.RunAsync(PhoneInput.BackKeyArguments, cancellationToken);

    /// <summary>The Home key: the app goes to the background and the launcher shows.</summary>
    public Task PressHomeAsync(CancellationToken cancellationToken) => adb.RunAsync(["shell", "input", "keyevent", "KEYCODE_HOME"], cancellationToken);

    /// <summary>
    /// Opens the app like a tap on its launcher icon: the same "main + launcher" start, so Android brings the app that is already
    /// running back to the front instead of starting a second copy (a plain <c>am start -n</c> has no launcher category).
    /// </summary>
    public Task OpenFromLauncherAsync(CancellationToken cancellationToken) =>
        adb.RunAsync(["shell", "am", "start", "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER", "-n", StartScreen], cancellationToken);

    /// <summary>The app's window is in front (not the launcher, not another app).</summary>
    public async Task<bool> IsInFrontAsync(CancellationToken cancellationToken) =>
        await FocusedPackageAsync(cancellationToken) == PackageId;

    /// <summary>The id of the task (the "stack of screens") the app's activity lives in, or null when the app has none. The same id = the same running app.</summary>
    public async Task<int?> TaskIdAsync(CancellationToken cancellationToken)
    {
        var text = await adb.RunAsync(["shell", "dumpsys", "activity", "activities"], cancellationToken);
        var match = Regex.Match(text, @"Task\{[0-9a-f]+ #(\d+)[^}]*" + Regex.Escape(PackageId));
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>The phone's Wi-Fi address (for example <c>192.168.31.145</c>), or null when it is not on Wi-Fi.</summary>
    public async Task<string?> WifiAddressAsync(CancellationToken cancellationToken)
    {
        var text = await adb.RunAsync(["shell", "ip", "-f", "inet", "addr", "show", "wlan0"], cancellationToken);
        var match = Regex.Match(text, @"inet (\d+\.\d+\.\d+\.\d+)/");
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>The answer of <c>ls -l /sdcard/Download/</c>.</summary>
    public Task<string> ListDownloadsAsync(CancellationToken cancellationToken) =>
        adb.RunAsync(["shell", "ls", "-l", "/sdcard/Download/"], cancellationToken);

    /// <summary>The names in the phone's Downloads folder, one per file.</summary>
    public async Task<IReadOnlyCollection<string>> ListDownloadNamesAsync(CancellationToken cancellationToken) =>
        (await adb.RunAsync(["shell", "ls", "-1", "/sdcard/Download/"], cancellationToken))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Deletes one file of the phone's Downloads folder (the check's own download, by exact name).</summary>
    public Task DeleteDownloadAsync(string fileName, CancellationToken cancellationToken) =>
        adb.RunAsync(["shell", "rm", "-f", "'/sdcard/Download/" + fileName.Replace("'", "") + "'"], cancellationToken);

    /// <summary>The height of the status bar in pixels (from "dumpsys window"), or null when it is not shown.</summary>
    public async Task<int?> StatusBarHeightAsync(CancellationToken cancellationToken) =>
        PhoneScreen.StatusBarHeight(await adb.RunAsync(["shell", "dumpsys", "window"], cancellationToken));
}
