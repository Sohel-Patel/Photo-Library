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
    /// is not a working app: never install it with "adb install". Gives the last lines of the build output when it fails.
    /// </summary>
    public static async Task<(bool Ok, string Tail)> InstallAsync(string repoRoot, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "build", Path.Combine("src", "PhotoLibrary.Mobile"), "-t:Install", "-nologo" })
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

    public Task StartAsync(CancellationToken cancellationToken) =>
        adb.RunAsync(["shell", "am", "start", "-n", StartScreen], cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) =>
        adb.RunAsync(["shell", "am", "force-stop", PackageId], cancellationToken);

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

    /// <summary>The height of the status bar in pixels (from "dumpsys window"), or null when it is not shown.</summary>
    public async Task<int?> StatusBarHeightAsync(CancellationToken cancellationToken) =>
        PhoneScreen.StatusBarHeight(await adb.RunAsync(["shell", "dumpsys", "window"], cancellationToken));
}
