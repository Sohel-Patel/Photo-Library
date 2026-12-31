#if DEBUG
using System.Globalization;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Mobile.PhoneBackup;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.DebugBackup;

// DEBUG BUILDS ONLY (task 3.8c), like the rest of this folder (one #if DEBUG around each whole file).
//
// Why it exists: the Backup tab is task 3.8d. Until then check 3.8 parts B and C start, stop and read the REAL backup (the same
// BackupController, foreground service, locks, notification and watchers a person will use) with "adb shell am broadcast" and read
// the answers from the log (tag PLBACKUP, one line "#<id> <answer>"). Nothing here is in the Release app.

/// <summary>Runs one Debug backup command and gives the answer as one line of text.</summary>
public sealed class DebugBackupHost(
    BackupController controller, AndroidBackupLocks locks, AndroidDeviceConditions conditions,
    AutoBackupSwitch auto, AndroidAutoBackupPlan plan, PhonePairing pairing)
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
                if (summary is null)
                {
                    return "no summary";
                }

                return string.Create(CultureInfo.InvariantCulture,
                    $"backedUp={summary.BackedUp} waiting={summary.Waiting} notAccepted={summary.NotAccepted} tooBig={summary.TooBig} deleted={summary.DeletedOnServer} stillWriting={summary.SkippedStillWriting} waitingBytes={summary.WaitingBytes} interrupted={summary.LastRunInterrupted}");

            case "choice":
                if (argument is "camera" or "everything")
                {
                    await controller.ChangeChoiceAsync(argument == "camera" ? BackupChoice.CameraOnly : BackupChoice.Everything, CancellationToken.None);
                }

                return $"choice={controller.Choice}";

            case "choice-note": // check 3.R measures the note a phone sees after an update
                Microsoft.Maui.Storage.Preferences.Default.Set("backup.choice-note", true);
                return "note on";

            case "wifi-only":
                controller.WifiOnly = argument is "on" or "true";
                return $"wifiOnly={controller.WifiOnly}";

            case "auto": // task 5.3c: check 5.3 switches it before the screens of 5.3e exist
                if (argument is "on" or "off")
                {
                    auto.Set(argument == "on");
                }

                return $"auto={auto.IsOn} jobs={plan.Describe()}";

            case "clock": // task 5.3d: check 5.3 Part B lets the reminder believe that some days have passed
                DebugClock.DaysAhead = int.Parse(argument, CultureInfo.InvariantCulture);
                return $"clock={DebugClock.DaysAhead}";

            case "pair": // the text of a QR code: an Android 10 emulator can not show the app's page, so nobody can log in there by hand
                var paired = await pairing.PairAsync(argument, "Check phone", confirmed: true, CancellationToken.None);
                return $"pair={paired.Outcome} {paired.Message}";

            case "battery-help":
                return BatteryHelp.Open(Android.App.Application.Context) ? "opened" : "no page opened";

            case "why-not":
                return controller.WhyNotStart()?.ToString() ?? "can start";

            case "clear-notifications":
                return ClearNotifications();

            default:
                return $"unknown command '{name}'";
        }
    }

    // Gate 3.9c (owner's decision): before step B3 of check 3.8 the app's own old notifications ("Backup complete" of an earlier run) are taken
    // out of the shade, so the check finds the NEW backup notification and its Stop button quickly. Never while a backup runs: its notification
    // belongs to the running foreground service.
    private string ClearNotifications()
    {
        if (controller.Status.IsBusy)
        {
            return "busy: nothing cleared";
        }

        var manager = Android.App.Application.Context.GetSystemService(Android.Content.Context.NotificationService) as Android.App.NotificationManager;
        if (manager is null)
        {
            return "no notification manager";
        }

        var count = manager.GetActiveNotifications()?.Length ?? 0;
        manager.CancelAll();
        return string.Create(CultureInfo.InvariantCulture, $"cleared {count}");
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
