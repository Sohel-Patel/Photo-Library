namespace PhotoLibrary.Backup.App;

// The small doors through which the phone app (task 3.8) tells the backup controller what it needs to know. The Android project
// fills them in (permissions, network, battery, the foreground service, the login, the saved settings); tests use fakes.

/// <summary>How much of the photo library the person allowed the app to read.</summary>
public enum PhotoAccess
{
    /// <summary>No access to photos and videos.</summary>
    None,

    /// <summary>Android 14+ "Select photos and videos": only the items the person picked. Backup does not start (owner answer 1).</summary>
    SelectedOnly,

    /// <summary>All photos and videos.</summary>
    All,
}

/// <summary>The permissions as they are right now (they can change in the phone's Settings at any time).</summary>
/// <param name="Photos">Photos and videos.</param>
/// <param name="PhotoLocation">ACCESS_MEDIA_LOCATION: without it Android removes the location from every file it hands over (D4).</param>
/// <param name="Notifications">POST_NOTIFICATIONS (Android 13+; true on older Android, which needs no permission). Backup runs without it.</param>
/// <param name="CanAskPhotos">False when Android no longer shows its question (refused twice): only the Settings app can give it now.</param>
/// <param name="CanAskLocation">The same for the photo location.</param>
/// <param name="CanAskNotifications">The same for notifications (Android 13+; before that the Settings app is the only way).</param>
public sealed record PermissionSnapshot(
    PhotoAccess Photos,
    bool PhotoLocation,
    bool Notifications,
    bool CanAskPhotos = true,
    bool CanAskLocation = true,
    bool CanAskNotifications = true,
    bool LocationNeedsPhotosFirst = false)
{
    /// <summary>Everything a backup needs (notifications are not needed).</summary>
    public bool AllowsBackup => Photos == PhotoAccess.All && PhotoLocation;
}

/// <summary>Reads the permissions now.</summary>
public interface IBackupPermissions
{
    PermissionSnapshot Read();
}

/// <summary>What kind of network the phone uses now.</summary>
public enum NetworkKind
{
    /// <summary>No network at all.</summary>
    None,

    /// <summary>A network that costs nothing per MB (Wi-Fi, Ethernet). "Wi-Fi only" means these (owner answer 5).</summary>
    Unmetered,

    /// <summary>Mobile data, or a Wi-Fi network marked "metered" (a phone's hotspot).</summary>
    Metered,
}

/// <summary>The network and the battery now.</summary>
/// <param name="BatteryPercent">0 to 100, or null when the phone does not say.</param>
/// <param name="Charging">True while plugged in.</param>
public sealed record DeviceConditions(NetworkKind Network, int? BatteryPercent, bool Charging);

/// <summary>The network and the battery, and a bell that rings when either changes.</summary>
public interface IDeviceConditions
{
    DeviceConditions Current { get; }

    event Action? Changed;
}

/// <summary>"Is the server on?" (the app's 3.4 status watch), and a bell that rings when it changes.</summary>
public interface IServerOnline
{
    bool IsOnline { get; }

    event Action? Changed;
}

/// <summary>Who is logged in to which server: the backup's target, or null when nobody is logged in.</summary>
public interface IBackupAccount
{
    BackupTarget? Current { get; }

    /// <summary>True while the app does not yet know who is logged in (the app just started and the user name is still being looked up, or the server did not answer yet). "Backup now" waits then; it is NOT the same as "not logged in".</summary>
    bool IsChecking { get; }
}

/// <summary>The person's backup settings, kept on the phone (Android Preferences).</summary>
public interface IBackupSettings
{
    /// <summary>"Wi-Fi only" (the default, owner answer 5) or "Wi-Fi and mobile data".</summary>
    bool WifiOnly { get; set; }

    /// <summary>What is backed up (task 5.2). "Everything" while none is saved.</summary>
    BackupChoice Choice { get; set; }

    /// <summary>True once a choice is saved (<see cref="BackupChoiceRules.DecideOnce"/>).</summary>
    bool HasChoice { get; }

    /// <summary>The Backup tab still has to show "New: choose what to back up" (a phone that updated).</summary>
    bool ShowNewChoiceNote { get; set; }

    /// <summary>Automatic backup (task 5.3). Off while nothing is saved.</summary>
    bool AutoBackup { get; set; }

    /// <summary>True once "automatic backup" is saved (<see cref="AutoBackupStart.DecideOnce"/>).</summary>
    bool HasAutoBackup { get; }

    /// <summary>The Backup tab still has to show "New: automatic backup" (a phone that updated).</summary>
    bool ShowAutoBackupNote { get; set; }

    /// <summary>What the person was told already since the last full backup (<see cref="ReminderRules"/>).</summary>
    IReadOnlySet<ReminderReason> RemindedFor { get; set; }
}

/// <summary>
/// Android's background jobs for the automatic backup (task 5.3): one about every hour and one soon after a new photo. Planning them again when
/// they are planned already is fine. Neither call may throw.
/// </summary>
public interface IAutoBackupPlan
{
    /// <param name="wifiOnly">Android starts the jobs only on a network that costs nothing.</param>
    void Plan(bool wifiOnly);

    void Remove();
}

/// <summary>
/// The phone's "stay awake" locks for a backup: on Android a partial wake lock (the CPU keeps running with the screen off) and a
/// Wi-Fi lock (Wi-Fi does not go to sleep), task 3.8c. The controller takes them ONCE when "Backup now" starts and lets them go
/// ONCE however the backup ends, so the battery is never drained by a lock that was forgotten. Neither call may throw.
/// </summary>
public interface IBackupLocks
{
    /// <param name="limit">Android lets the locks go by itself after this time, also when the app forgets it (automatic runs). Null: no limit.</param>
    void Acquire(TimeSpan? limit);

    void Release();
}

/// <summary>
/// Starts the place where a backup runs: on Android the foreground service (task 3.8c), which then calls
/// <see cref="BackupController.RunAsync"/> and ends itself when that returns. Throws when Android refuses to start it.
/// </summary>
public interface IBackupHost
{
    void Start();
}
