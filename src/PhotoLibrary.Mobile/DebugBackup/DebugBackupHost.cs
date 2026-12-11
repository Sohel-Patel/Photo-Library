#if DEBUG
using System.Globalization;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Mobile.PhoneBackup;

namespace PhotoLibrary.Mobile.DebugBackup;

// DEBUG BUILDS ONLY (task 3.8c), like the rest of this folder (one #if DEBUG around each whole file).
//
// Why it exists: the Backup tab is task 3.8d. Until then check 3.8 parts B and C start, stop and read the REAL backup (the same
// BackupController, foreground service, locks, notification and watchers a person will use) with "adb shell am broadcast" and read
// the answers from the log (tag PLBACKUP, one line "#<id> <answer>"). Nothing here is in the Release app.

/// <summary>Runs one Debug backup command and gives the answer as one line of text.</summary>
public sealed class DebugBackupHost(BackupController controller, AndroidBackupLocks locks, AndroidDeviceConditions conditions)
{
    public async Task<string> RunCommandAsync(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var name = parts.Length > 0 ? parts[0] : "";
        var argument = parts.Length > 1 ? parts[1] : "";

        switch (name)
        {
            case "start":
                var block = controller.Start();
                return block is null ? "started" : $"blocked {block}";

            case "stop":
                controller.Stop(StopReason.Person);
                return "stop sent";

            case "stop-time-limit":
                controller.Stop(StopReason.AndroidTimeLimit);
                return "stop sent (time limit)";

            case "status":
                return Status();

            case "summary":
                var summary = await controller.RefreshAsync(CancellationToken.None);
                return string.Create(CultureInfo.InvariantCulture,
                    $"backedUp={summary.BackedUp} waiting={summary.Waiting} notAccepted={summary.NotAccepted} tooBig={summary.TooBig} deleted={summary.DeletedOnServer} stillWriting={summary.SkippedStillWriting} waitingBytes={summary.WaitingBytes} interrupted={summary.LastRunInterrupted}");

            case "wifi-only":
                controller.WifiOnly = argument is "on" or "true";
                return $"wifiOnly={controller.WifiOnly}";

            case "battery-help":
                return BatteryHelp.Open(Android.App.Application.Context) ? "opened" : "no page opened";

            case "why-not":
                return controller.WhyNotStart()?.ToString() ?? "can start";

            default:
                return $"unknown command '{name}'";
        }
    }

    private string Status()
    {
        var status = controller.Status;
        var p = status.Progress;
        var device = conditions.Current;
        return string.Create(CultureInfo.InvariantCulture,
            $"phase={status.Phase} stage={p?.Stage.ToString() ?? "-"} item={p?.ItemNumber ?? 0}/{p?.ItemCount ?? 0} file={p?.FileName ?? "-"} done={p?.BytesDone ?? 0}/{p?.BytesTotal ?? 0} sent={p?.RunBytesSent ?? 0} " +
            $"pause={status.PauseReason ?? "-"} last={(status.LastResult is { } r ? $"{r.Kind}:{r.Message}" : "-")} " +
            $"appLocksHeld={locks.IsHeld} network={device.Network} battery={device.BatteryPercent?.ToString(CultureInfo.InvariantCulture) ?? "?"} charging={device.Charging}");
    }
}
#endif
