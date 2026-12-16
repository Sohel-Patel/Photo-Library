using System.Globalization;

using PhotoLibrary.Backup.Engine;

namespace PhotoLibrary.Backup.App;

/// <summary>
/// Every word of the Backup tab and the backup notification (task 3.8), in one place. Calm words: a backup that waits or pauses is
/// normal, not an error. Numbers are written the same way on every phone; times use the phone's own short time format.
/// </summary>
public static class BackupTexts
{
    // ---------------------------------------------------------------- why Backup now cannot start

    public const string AlreadyRunning = "A backup is already running.";

    public const string CheckingAccount = "Checking…";

    public const string NotLoggedIn = "Log in to your server first.";

    public const string PhotosNotAllowed = "Backup needs access to your photos and videos.";

    public const string OnlySomePhotos =
        "You allowed only some photos. Backup copies all your photos and videos, so it needs \"Allow all\".";

    public const string LocationNotAllowed =
        "Backup needs the photo location permission. Without it, Android removes the place from every photo it gives the app, " +
        "and your server would get changed copies.";

    public const string ServerOff = "Backup now works when your server is on.";

    /// <summary>The sentence for a reason why Backup now cannot start.</summary>
    public static string For(StartBlock block) => block switch
    {
        StartBlock.AlreadyRunning => AlreadyRunning,
        StartBlock.CheckingAccount => CheckingAccount,
        StartBlock.NotLoggedIn => NotLoggedIn,
        StartBlock.PhotosNotAllowed => PhotosNotAllowed,
        StartBlock.OnlySomePhotos => OnlySomePhotos,
        StartBlock.LocationNotAllowed => LocationNotAllowed,
        _ => ServerOff,
    };

    // ---------------------------------------------------------------- pauses and ends

    public const string PausedWaitingForWifi = "Waiting for Wi-Fi";

    public const string PausedLowBattery = "Battery below 15 %. The backup goes on when the phone is charging.";

    public const string Stopped = "Backup stopped. It goes on from here next time.";

    public const string StoppedByAndroidTimeLimit =
        "Android stops a backup after 6 hours. Tap Backup now to continue: it goes on where it stopped.";

    public static string CouldNotStart(string why) => $"The backup could not start: {why}";

    /// <summary>Android accepted the start of the backup service but never ran it (<see cref="BackupController.StartLimit"/>).</summary>
    public const string ServiceDidNotStart = "The backup did not start. Tap Backup now to try again.";

    public static string Failed(string why) => $"The backup stopped because of a problem: {why}";

    /// <summary>The run never ended: the app was closed or killed while it went on (owner answer 2: no automatic restart).</summary>
    public static string Interrupted(DateTimeOffset started, TimeProvider time, CultureInfo culture) =>
        $"The backup that started {When(started, time, culture)} was stopped before it ended. " +
        "Tap Backup now to continue: it goes on where it stopped.";

    // ---------------------------------------------------------------- buttons on the lists

    public const string WaitUntilTheBackupEnds = "Wait until the backup has ended.";

    public const string NeedsTheServer = "This works when your server is on.";

    public static string WillBeBackedUp(int count) => count == 0
        ? "Nothing to change."
        : $"{Items(count)} will be backed up at the next Backup now.";

    public static string BackUpAgainQuestion(int count) =>
        $"Back up {Items(count)} again? You deleted {(count == 1 ? "it" : "them")} forever on the server. " +
        $"{(count == 1 ? "It" : "They")} will be uploaded at the next Backup now.";

    // ---------------------------------------------------------------- the main card

    public const string StartingBackup = "Starting the backup…";

    public const string Stopping = "Stopping…";

    public const string ReadingList = "Reading the backup list…";

    public const string NoBackupYet = "No backup yet. Tap Backup now to start.";

    public static string Complete(DateTimeOffset ended, TimeProvider time, CultureInfo culture) =>
        $"Backup complete · last backup {When(ended, time, culture)}";

    public static string NotBackedUpYet(int count) => $"{Items(count)} not backed up yet";

    /// <summary>"Backup finished · 1 item could not be backed up": the headline of a finished run that left items "Not accepted" (gate 3.9c).</summary>
    public static string FinishedWithNotAccepted(int count) => BackupRunResult.FinishedWithNotAccepted(count);

    /// <summary>The notification's line under "Backup finished": where to look.</summary>
    public static string NotAcceptedNotice(int count) =>
        $"{Items(count)} could not be backed up. See \"{CountNotAccepted}\" on the Backup tab.";

    public static string LastBackup(DateTimeOffset ended, TimeProvider time, CultureInfo culture) =>
        $"Last backup {When(ended, time, culture)}";

    /// <summary>What the engine is doing, in plain words.</summary>
    public static string Stage(BackupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var of = progress.ItemCount > 0 ? $" ({Number(progress.ItemNumber)} of {Number(progress.ItemCount)})" : "";
        return progress.Stage switch
        {
            BackupStage.Scanning => "Looking for new photos and videos…",
            BackupStage.Fingerprinting => $"Checking the files on the phone{of}…",
            BackupStage.Checking => $"Asking the server what it already has{of}…",
            BackupStage.Uploading => progress.ItemCount > 0
                ? $"Sending {Number(progress.ItemNumber)} of {Number(progress.ItemCount)}"
                : "Sending",
            BackupStage.Confirming => "Making sure the server kept it…",
            BackupStage.WaitingForServer => "Waiting for the server. The backup goes on when it answers.",
            BackupStage.Paused => Paused(progress.Reason),
            _ => "Backing up…",
        };
    }

    public static string Paused(string? reason) => string.IsNullOrWhiteSpace(reason) ? "Paused" : $"Paused: {reason}";

    /// <summary>"IMG_2041.jpg · 1.2 of 4.0 GB · 3.4 MB/s" (the parts that are known).</summary>
    public static string? FileLine(BackupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (progress.FileName is null)
        {
            return null;
        }

        var parts = new List<string> { progress.FileName };
        if (progress.BytesTotal > 0)
        {
            parts.Add($"{Size(progress.BytesDone)} of {Size(progress.BytesTotal)}");
        }

        if (progress.Stage == BackupStage.Uploading && progress.BytesPerSecond > 0)
        {
            parts.Add($"{Size((long)progress.BytesPerSecond)}/s");
        }

        return string.Join(" · ", parts);
    }

    public static string SendEstimate(long waitingBytes, long? roomBytes) => roomBytes is { } room
        ? $"About {Size(waitingBytes)} to send · the server has room for {Size(room)}"
        : $"About {Size(waitingBytes)} to send";

    public const string MoreThanTheRoom =
        "This is more than your server has room for. What fits is sent; then the backup stops and says why.";

    public const string NotificationsOff = "Notifications are off, so you will not see the progress outside the app.";

    // ---------------------------------------------------------------- the page's buttons and the Wi-Fi setting (task 3.8d)

    public const string PageTitle = "Backup";
    public const string BackupNowButton = "Backup now";
    public const string StopButton = "Stop";
    public const string SetUpBackupButton = "Set up backup";
    public const string PermissionsButton = "Permissions";

    /// <summary>The one sentence of the permission card on the Backup tab (it used to say the same thing twice).</summary>
    public const string SetUpCardText = "Backup needs permission to read your photos and videos.";
    public const string CountsTitle = "Your photos and videos";

    public const string WifiTitle = "Back up over";
    public const string WifiOnlyOption = "Wi-Fi only";
    public const string WifiAndMobileOption = "Wi-Fi and mobile data";

    public const string WifiOnlyHint = "Nothing is sent over mobile data. Your phone's hotspot counts as mobile data.";
    public const string WifiAndMobileHint = "The backup also uses mobile data. Photos and videos are big: this can cost money.";

    // ---------------------------------------------------------------- counts

    public const string CountBackedUp = "Backed up";
    public const string CountWaiting = "Waiting";
    public const string CountNotAccepted = "Not accepted";
    public const string CountTooBig = "Too big";
    public const string CountDeletedOnServer = "Deleted on the server";
    public const string CountStillWriting = "Still being written";

    // ---------------------------------------------------------------- the battery help card (owner answer 3: only after an interruption)

    public const string BatteryHelpTitle = "Did your phone stop the backup?";

    public const string BatteryHelpText =
        "Some phones close apps to save battery, even during a backup. To let the backup run with the screen off, allow the app to " +
        "run in the background. On Oppo, OnePlus and Realme phones (ColorOS): Settings › Apps › PhotoLibrary › Battery usage › " +
        "\"Allow background activity\". It also helps to lock the app in the recent apps.";

    public const string BatteryHelpButton = "Open battery settings";

    public const string BatterySettingsNotFound = "This phone has no page for that. Open Settings › Apps › PhotoLibrary yourself.";

    // ---------------------------------------------------------------- the notification

    public const string NotificationRunning = "Backing up photos";
    public const string NotificationPaused = "Backup paused";
    public const string NotificationWaiting = "Backup is waiting for the server";
    public const string NotificationComplete = "Backup complete";
    public const string NotificationFinished = "Backup finished";
    public const string NotificationEnded = "Backup ended";
    public const string NotificationStop = "Stop";

    /// <summary>The lock-screen version while a backup runs or is paused: no file names, no counts, no sizes.</summary>
    public const string NotificationPublicRunning = "Backing up photos…";

    // ---------------------------------------------------------------- small helpers

    /// <summary>"1 item", "312 items", "1,204 items".</summary>
    public static string Items(int count) => count == 1 ? "1 item" : $"{Number(count)} items";

    /// <summary>120 GB, 12.3 GB, 800 MB, 2.4 MB (1 GB = 1024 MB, like the rest of the app).</summary>
    /// <summary>
    /// Like <see cref="Size"/>, but when <paramref name="other"/> would read the SAME (a 4,097 MB file and a 4,096 MB limit are both
    /// "4 GB") it gives exact megabytes ("4,097 MB"), so two different sizes never look equal.
    /// </summary>
    public static string SizeNextTo(long bytes, long other)
    {
        var plain = Size(bytes);
        if (bytes == other || plain != Size(other))
        {
            return plain;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, bytes) / (1024.0 * 1024):N0} MB");
    }

    public static string Size(long bytes)
    {
        const double Mb = 1024.0 * 1024;
        const double Gb = Mb * 1024;
        var value = Math.Max(0, bytes);
        if (value >= Gb * 10)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{value / Gb:N0} GB");
        }

        if (value >= Gb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{value / Gb:0.#} GB");
        }

        if (value >= Mb * 10)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{value / Mb:N0} MB");
        }

        // A small file still shows something: 0.1 MB, never 0 MB.
        var mb = value / Mb;
        return value > 0 && mb < 0.1 ? "0.1 MB" : string.Create(CultureInfo.InvariantCulture, $"{mb:0.#} MB");
    }

    /// <summary>
    /// "at 14:20" today, "yesterday at 14:20", "on 5 Dec at 14:20", "on 5 Dec 2025 at 14:20" in another year. The day is the day on the
    /// phone (the same rule as the server chip's "last seen").
    /// </summary>
    public static string When(DateTimeOffset moment, TimeProvider time, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(time);
        var local = TimeZoneInfo.ConvertTime(moment, time.LocalTimeZone);
        var today = TimeZoneInfo.ConvertTime(time.GetUtcNow(), time.LocalTimeZone).Date;
        var clock = local.ToString("t", culture);

        if (local.Date >= today)
        {
            return $"at {clock}";
        }

        if (local.Date == today.AddDays(-1))
        {
            return $"yesterday at {clock}";
        }

        return $"on {local.ToString(local.Year == today.Year ? "d MMM" : "d MMM yyyy", culture)} at {clock}";
    }

    private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
