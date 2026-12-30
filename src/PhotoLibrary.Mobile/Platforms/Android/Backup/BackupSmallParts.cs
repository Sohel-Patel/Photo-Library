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

/// <summary>"Wi-Fi only" and "What to back up" are kept in the app's Preferences. Wi-Fi only is on by default (owner answer 5).</summary>
public sealed class PreferencesBackupSettings : IBackupSettings
{
    private const string WifiOnlyKey = "backup.wifi-only";
    private const string ChoiceKey = "backup.choice";
    private const string NewChoiceNoteKey = "backup.choice-note";
    private const string AutoBackupKey = "backup.auto";
    private const string AutoBackupNoteKey = "backup.auto-note";
    private const string RemindedForKey = "backup.reminded-for";

    public BackupChoice Choice
    {
        get => Enum.TryParse<BackupChoice>(Preferences.Default.Get(ChoiceKey, ""), out var choice) ? choice : BackupChoice.Everything;
        set => Preferences.Default.Set(ChoiceKey, value.ToString());
    }

    public bool HasChoice => Preferences.Default.ContainsKey(ChoiceKey);

    public bool ShowNewChoiceNote
    {
        get => Preferences.Default.Get(NewChoiceNoteKey, false);
        set => Preferences.Default.Set(NewChoiceNoteKey, value);
    }

    public bool AutoBackup
    {
        get => Preferences.Default.Get(AutoBackupKey, false);
        set => Preferences.Default.Set(AutoBackupKey, value);
    }

    public bool HasAutoBackup => Preferences.Default.ContainsKey(AutoBackupKey);

    public bool ShowAutoBackupNote
    {
        get => Preferences.Default.Get(AutoBackupNoteKey, false);
        set => Preferences.Default.Set(AutoBackupNoteKey, value);
    }

    public IReadOnlySet<ReminderReason> RemindedFor
    {
        get => ReminderRules.FromText(Preferences.Default.Get(RemindedForKey, ""));
        set => Preferences.Default.Set(RemindedForKey, ReminderRules.ToText(value));
    }

    /// <summary>
    /// Saves the starting choice (task 5.2d; the rule is <see cref="BackupChoiceRules"/>) and the starting automatic backup (task 5.3;
    /// <see cref="AutoBackupStart"/>) at the first start that has none. Call it at every app start before anything is saved: what is saved
    /// already counts as "this app was used before".
    /// </summary>
    public void DecideChoiceAtStart()
    {
        if (HasChoice && HasAutoBackup)
        {
            return;
        }

        long? firstInstall = null;
        long? lastUpdate = null;
        try
        {
            var context = Android.App.Application.Context;
#pragma warning disable CA1422 // the newer overload needs Android 13; this one answers on every version we run on
            var info = context.PackageManager?.GetPackageInfo(context.PackageName!, (Android.Content.PM.PackageInfoFlags)0);
#pragma warning restore CA1422
            firstInstall = info?.FirstInstallTime;
            lastUpdate = info?.LastUpdateTime;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Not known: the rule then keeps "Everything".
        }

        var hasSavedData = Preferences.Default.ContainsKey("server.address")
            || Preferences.Default.ContainsKey(WifiOnlyKey)
            || File.Exists(Path.Combine(FileSystem.AppDataDirectory, "backup", "list.db"));

        // A phone with a choice already was used before, whatever Android says about its install.
        AutoBackupStart.DecideOnce(this, HasChoice ? InstallKind.Updated : BackupChoiceRules.KindOf(firstInstall, lastUpdate, hasSavedData));
        BackupChoiceRules.DecideOnce(this, firstInstall, lastUpdate, hasSavedData);
    }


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
