using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.Ra: starts the virtual phone (Android 16) and waits until Android is ready. It is a helper, not a test of the app:
/// it needs no server, no login and no phone. The emulator keeps running afterwards; stop it with <see cref="EmulatorStopCheck"/>.
/// Set PL_EMULATOR_WINDOW=1 to see the emulator's window (the default is no window).
/// </summary>
public sealed class EmulatorStartCheck : IVisualCheck
{
    public string Name => "emulator-start";

    public string Description => "Starts the Android 16 emulator (cold, no window) and waits until Android is ready; prints its serial for --device";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var androidHome = Environment.GetEnvironmentVariable("ANDROID_HOME");
        var window = Environment.GetEnvironmentVariable("PL_EMULATOR_WINDOW") == "1";
        var log = Path.Combine(Path.GetTempPath(), "PhotoLibrary.VisualChecks", "emulator.log");
        var serial = await Emulator.StartAsync(androidHome, log, window, TimeSpan.FromMinutes(5), run.Note, cancellationToken);
        run.Check(true, $"The emulator {Emulator.AvdName} is running and Android has started: use --device {serial}");

        // A little about this device, so the report says what was tested.
        var adb = await Adb.ConnectAsync(androidHome, serial, cancellationToken);
        var release = (await adb.RunAsync(["shell", "getprop", "ro.build.version.release"], cancellationToken)).Trim();
        var apiLevel = (await adb.RunAsync(["shell", "getprop", "ro.build.version.sdk"], cancellationToken)).Trim();
        var abi = (await adb.RunAsync(["shell", "getprop", "ro.product.cpu.abi"], cancellationToken)).Trim();
        run.Note($"Android {release} (API {apiLevel}), {abi}");
    }
}

/// <summary>Task 3.Ra: stops the virtual phone again.</summary>
public sealed class EmulatorStopCheck : IVisualCheck
{
    public string Name => "emulator-stop";

    public string Description => "Stops the Android 16 emulator";

    public bool NeedsLogin => false;

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var stopped = await Emulator.StopAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), cancellationToken);
        run.Check(true, stopped is null ? "No emulator was running" : $"The emulator {stopped} is stopped");
    }
}
