namespace PhotoLibrary.Backup.App;

/// <summary>Why "Backup now" cannot start. The order is the order of <see cref="StartRules.Check"/>.</summary>
public enum StartBlock
{
    AlreadyRunning,
    CheckingAccount,
    NotLoggedIn,
    PhotosNotAllowed,
    OnlySomePhotos,
    LocationNotAllowed,
    ServerOff,

    /// <summary>The phone is being scanned after a change of the backup choice (task 5.2d).</summary>
    CheckingPhotos,
}

/// <summary>The one rule for "may Backup now start?" (plain C#, no phone).</summary>
public static class StartRules
{
    /// <summary>Null when a backup may start; otherwise the first reason why not.</summary>
    public static StartBlock? Check(bool running, bool loggedIn, PermissionSnapshot permissions, bool serverOn, bool accountChecking = false)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        if (running)
        {
            return StartBlock.AlreadyRunning;
        }

        if (!loggedIn && accountChecking)
        {
            // Not known yet who is logged in. With the server off the answer cannot come, so that is the more useful word.
            return serverOn ? StartBlock.CheckingAccount : StartBlock.ServerOff;
        }

        if (!loggedIn)
        {
            return StartBlock.NotLoggedIn;
        }

        return permissions.Photos switch
        {
            PhotoAccess.None => StartBlock.PhotosNotAllowed,
            PhotoAccess.SelectedOnly => StartBlock.OnlySomePhotos,               // owner answer 1: all or nothing
            _ when !permissions.PhotoLocation => StartBlock.LocationNotAllowed,  // D4
            _ when !serverOn => StartBlock.ServerOff,
            _ => null,
        };
    }
}

/// <summary>What the pause hook should do now: the reason to pause, or null to go on.</summary>
/// <param name="PausedForBattery">True while the battery rule holds the pause (it lets go only above <see cref="PauseRules.ResumeAbovePercent"/>).</param>
public sealed record PauseDecision(string? Reason, bool PausedForBattery);

/// <summary>When a backup pauses by itself: low battery (owner answer 4) and "Wi-Fi only" on a network that costs money (answer 5).</summary>
public static class PauseRules
{
    /// <summary>Below this battery level (and not charging) the backup pauses.</summary>
    public const int LowBatteryPercent = 15;

    /// <summary>A battery pause ends when the phone charges or the level is above this.</summary>
    public const int ResumeAbovePercent = 20;

    /// <summary>
    /// The decision for these conditions. <paramref name="pausedForBattery"/> is the last decision's flag: between 15 and 20 %
    /// the battery pause stays as it was, so the backup does not start and stop at every percent.
    /// </summary>
    public static PauseDecision Decide(DeviceConditions conditions, bool wifiOnly, bool pausedForBattery)
    {
        ArgumentNullException.ThrowIfNull(conditions);

        var batteryLow = pausedForBattery
            ? !conditions.Charging && conditions.BatteryPercent is { } held && held <= ResumeAbovePercent
            : !conditions.Charging && conditions.BatteryPercent is { } level && level < LowBatteryPercent;

        if (batteryLow)
        {
            return new PauseDecision(BackupTexts.PausedLowBattery, PausedForBattery: true);
        }

        if (wifiOnly && conditions.Network != NetworkKind.Unmetered)
        {
            return new PauseDecision(BackupTexts.PausedWaitingForWifi, PausedForBattery: false);
        }

        return new PauseDecision(null, PausedForBattery: false);
    }
}
