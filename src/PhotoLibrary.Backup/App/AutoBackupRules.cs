namespace PhotoLibrary.Backup.App;

/// <summary>Why an automatic run does nothing this time. All of them are normal: the next job tries again.</summary>
public enum AutoBackupBlock
{
    SwitchedOff,

    /// <summary>No server saved, or nobody logged in.</summary>
    NotLoggedIn,

    /// <summary>A backup is running already (by hand or automatic).</summary>
    AlreadyRunning,

    /// <summary>The person has not tapped "Backup now" once yet (question A5).</summary>
    NoFirstBackup,

    PhotosNotAllowed,
    OnlySomePhotos,
    LocationNotAllowed,
    BatteryLow,

    /// <summary>"Wi-Fi only", and the phone is not on a network that costs nothing.</summary>
    WaitingForWifi,

    NoNetwork,

    /// <summary>Every photo of the choice is backed up. The server is not asked and the login is not used.</summary>
    NothingWaiting,

    ServerOff,

    /// <summary>The server answers, but not over the encrypted connection with its own key (question A8).</summary>
    ServerNotProven,
}

/// <summary>What the one question "are you there?" found out.</summary>
public enum AutoServerAnswer
{
    /// <summary>The saved server answered over the encrypted connection and proved its key.</summary>
    Ready,

    Off,

    /// <summary>Something answered, but it is not our server over an encrypted connection. Nothing is sent to it.</summary>
    NotProven,
}

/// <summary>Everything an automatic run must know about the phone before it looks for new photos.</summary>
public sealed record AutoBackupFacts(
    bool SwitchedOn,
    bool LoggedIn,
    bool Running,
    bool FirstBackupByHandDone,
    PermissionSnapshot Permissions,
    DeviceConditions Device,
    bool WifiOnly);

/// <summary>
/// May an automatic backup start now (task 5.3)? The cheap questions come first: the phone, then its own photo list, and only when a photo
/// waits, the server. Unlike "Backup now", an automatic run never waits for anything; the next job tries again.
/// </summary>
public static class AutoBackupRules
{
    /// <summary>Null when a run may start; otherwise the first reason why not.</summary>
    /// <param name="isAnythingWaiting">Looks at the phone's photos and its own list. Makes no request.</param>
    /// <param name="askServer">Asks the server once. Called only when something waits.</param>
    public static async Task<AutoBackupBlock?> WhyNotAsync(
        AutoBackupFacts facts,
        Func<CancellationToken, Task<bool>> isAnythingWaiting,
        Func<CancellationToken, Task<AutoServerAnswer>> askServer,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(isAnythingWaiting);
        ArgumentNullException.ThrowIfNull(askServer);

        if (WhyNotNow(facts) is { } block)
        {
            return block;
        }

        if (!await isAnythingWaiting(cancellationToken))
        {
            return AutoBackupBlock.NothingWaiting;
        }

        return await askServer(cancellationToken) switch
        {
            AutoServerAnswer.Ready => null,
            AutoServerAnswer.NotProven => AutoBackupBlock.ServerNotProven,
            _ => AutoBackupBlock.ServerOff,
        };
    }

    /// <summary>The part that needs only the phone.</summary>
    public static AutoBackupBlock? WhyNotNow(AutoBackupFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (!facts.SwitchedOn)
        {
            return AutoBackupBlock.SwitchedOff;
        }

        if (!facts.LoggedIn)
        {
            return AutoBackupBlock.NotLoggedIn;
        }

        if (facts.Running)
        {
            return AutoBackupBlock.AlreadyRunning;
        }

        if (!facts.FirstBackupByHandDone)
        {
            return AutoBackupBlock.NoFirstBackup;
        }

        switch (facts.Permissions.Photos)
        {
            case PhotoAccess.None:
                return AutoBackupBlock.PhotosNotAllowed;
            case PhotoAccess.SelectedOnly:
                return AutoBackupBlock.OnlySomePhotos;
        }

        if (!facts.Permissions.PhotoLocation)
        {
            return AutoBackupBlock.LocationNotAllowed;
        }

        if (facts.Device.Network == NetworkKind.None)
        {
            return AutoBackupBlock.NoNetwork;
        }

        // The same battery and Wi-Fi rules as a backup by hand. There they pause; here they end.
        var pause = PauseRules.Decide(facts.Device, facts.WifiOnly, pausedForBattery: false);
        return pause switch
        {
            { PausedForBattery: true } => AutoBackupBlock.BatteryLow,
            { Reason: not null } => AutoBackupBlock.WaitingForWifi,
            _ => null,
        };
    }
}
