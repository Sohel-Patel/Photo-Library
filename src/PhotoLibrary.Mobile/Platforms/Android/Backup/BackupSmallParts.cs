using Android.Content;
using Android.Provider;
using AndroidX.Core.Content;
using PhotoLibrary.Backup;
using PhotoLibrary.Backup.App;
using PhotoLibrary.UI.Connect;
using AndroidUri = Android.Net.Uri;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>Starts the foreground service where a backup runs (task 3.8c). Throws when Android refuses; the controller then says so.</summary>
public sealed class AndroidBackupHost : IBackupHost
{
    public void Start()
    {
        var context = Android.App.Application.Context;
        ContextCompat.StartForegroundService(context, new Intent(context, typeof(BackupForegroundService)));
    }
}

/// <summary>"Wi-Fi only" is kept in the app's Preferences. The default is on (owner answer 5).</summary>
public sealed class PreferencesBackupSettings : IBackupSettings
{
    private const string WifiOnlyKey = "backup.wifi-only";

    public bool WifiOnly
    {
        get => Preferences.Default.Get(WifiOnlyKey, true);
        set => Preferences.Default.Set(WifiOnlyKey, value);
    }
}

/// <summary>"Is the server on?" for the backup rules, from the 3.4 status watch.</summary>
public sealed class ServerOnlineFromWatch(ServerStatusWatch watch) : IServerOnline
{
    public bool IsOnline => watch.IsOnline;

    public event Action? Changed
    {
        add => watch.Changed += value;
        remove => watch.Changed -= value;
    }
}

/// <summary>
/// "Is a running backup waiting for the server?" Then the app may look for the server at a new address, also with the screen off (task 4.9d). The
/// controller is asked for late: it is made after the finder, and it uses the same server parts.
/// </summary>
public sealed class WaitingBackupFromController(Func<BackupController> controller) : IWaitingBackup
{
    public bool IsWaitingForServer =>
        controller().Status is { Phase: BackupPhase.Running, Progress.Stage: PhotoLibrary.Backup.Engine.BackupStage.WaitingForServer };
}

/// <summary>The links of the battery help card (task 3.8c, owner answer 3). It only OPENS Android's pages; the app never asks to be taken off the battery list by itself.</summary>
public static class BatteryHelp
{
    /// <summary>Opens the first of <see cref="BatteryHelpLinks.Order"/> that this phone has. False when none opened.</summary>
    public static bool Open(Context context)
    {
        foreach (var target in BatteryHelpLinks.Order)
        {
            try
            {
                var intent = target switch
                {
                    BatteryHelpTarget.AppInfo => new Intent(Settings.ActionApplicationDetailsSettings, AndroidUri.FromParts("package", context.PackageName, null)),
                    _ => new Intent(Settings.ActionIgnoreBatteryOptimizationSettings),
                };
                intent.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(intent);
                return true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // This phone has no such page: try the next one.
            }
        }

        return false;
    }
}
