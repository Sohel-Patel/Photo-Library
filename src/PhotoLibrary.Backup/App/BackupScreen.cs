using System.Globalization;

using PhotoLibrary.Backup.Engine;

namespace PhotoLibrary.Backup.App;

/// <summary>Which list a count opens on the Backup tab (task 3.8d).</summary>
public enum BackupListKind
{
    None,
    NotAccepted,
    TooBig,
    DeletedOnServer,
}

/// <summary>One line of counts: "Backed up 1,204".</summary>
public sealed record BackupCount(string Label, int Count, BackupListKind Opens);

/// <summary>The card "What to back up" (task 5.2d).</summary>
/// <param name="Selected">The choice now.</param>
/// <param name="Locked">The choice cannot be changed now.</param>
/// <param name="LockedNote">Why, or null.</param>
/// <param name="NotBackedUpLine">What "Camera only" leaves out, or null.</param>
public sealed record ChoiceCard(BackupChoice Selected, bool Locked, string? LockedNote, string? NotBackedUpLine);

/// <summary>What the Backup tab knows about the automatic backup (task 5.3e).</summary>
public sealed record AutoBackupView(bool On, bool WifiOnly);

/// <summary>The card "Automatic backup" (task 5.3e). It is always on the tab, so "Last full backup" is always in sight.</summary>
/// <param name="On">The switch.</param>
/// <param name="Text">What on or off means, in plain words.</param>
/// <param name="LastFullLine">"Last full backup yesterday at 21:40"; null only while the phone's list is not read yet.</param>
/// <param name="WaitingLine">How many wait; null when that is not known.</param>
/// <param name="StartsAfter">On, but "Backup now" was never tapped; else null.</param>
public sealed record AutoBackupCard(bool On, string Text, string? LastFullLine, string? WaitingLine, string? StartsAfter);

/// <summary>
/// What the Backup tab shows, worked out from the controller's <see cref="BackupStatus"/> and the facts around it. Plain C#, so every
/// rule of the screen is tested on the PC; the Razor page (task 3.8d) only draws these fields.
/// </summary>
/// <param name="Headline">The big line: "Backup complete · last backup at 14:20", "Sending 34 of 512", "312 items not backed up yet"...</param>
/// <param name="Detail">A second line: the file being sent, or how the last run ended. Null when there is nothing to add.</param>
/// <param name="Percent">0 to 100 for the progress bar while sending or checking files; null = no bar (or a bar with no number).</param>
/// <param name="CanStart">"Backup now" can be tapped.</param>
/// <param name="StartNote">Why "Backup now" cannot be tapped (null when it can, or while a backup runs).</param>
/// <param name="NeedsPermissions">Show the "Set up backup" card (a permission that backup needs is missing).</param>
/// <param name="ShowStop">Show the Stop button (a backup is going on).</param>
/// <param name="StopEnabled">False while it is already stopping.</param>
/// <param name="Counts">The counts, in the order of the screen. Backed up and Waiting always; the others only when not zero.</param>
/// <param name="SendEstimate">"About 3.2 GB to send · the server has room for 40 GB", while idle with items waiting.</param>
/// <param name="RoomWarning">Shown when the waiting bytes are more than the room the server has.</param>
/// <param name="NotificationsNote">Shown when notifications are off (owner answer 6: the backup still runs).</param>
/// <param name="ShowBatteryHelp">Show the battery help card: only after a backup the phone stopped (owner answer 3).</param>
/// <param name="Choice">The "What to back up" card; null while a permission is missing (the setup page has the choice then).</param>
/// <param name="NoCameraPhotos">The headline is the warning "No camera photos found", not an end of a backup.</param>
public sealed record BackupScreen(
    string Headline,
    string? Detail,
    double? Percent,
    bool CanStart,
    string? StartNote,
    bool NeedsPermissions,
    bool ShowStop,
    bool StopEnabled,
    IReadOnlyList<BackupCount> Counts,
    string? SendEstimate,
    string? RoomWarning,
    string? NotificationsNote,
    bool ShowBatteryHelp,
    ChoiceCard? Choice = null,
    bool NoCameraPhotos = false,
    AutoBackupCard? Auto = null)
{
    /// <param name="status">The controller's status now.</param>
    /// <param name="whyNotStart">The controller's <see cref="BackupController.WhyNotStart"/> now.</param>
    /// <param name="permissions">The permissions now.</param>
    /// <param name="roomBytes">The room the server has for this person (<c>server/status</c>), or null when not known.</param>
    public static BackupScreen From(
        BackupStatus status,
        StartBlock? whyNotStart,
        PermissionSnapshot permissions,
        long? roomBytes,
        TimeProvider time,
        CultureInfo culture,
        BackupChoice choice = BackupChoice.Everything,
        AutoBackupView? auto = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(permissions);

        var summary = status.Summary;
        var busy = status.IsBusy;
        var (headline, detail, percent) = busy ? Running(status) : Idle(status, time, culture);

        var counts = new List<BackupCount>();
        if (summary is not null)
        {
            counts.Add(new BackupCount(BackupTexts.CountBackedUp, summary.BackedUp, BackupListKind.None));
            counts.Add(new BackupCount(BackupTexts.CountWaiting, summary.Waiting, BackupListKind.None));
            AddIfAny(counts, BackupTexts.CountNotAccepted, summary.NotAccepted, BackupListKind.NotAccepted);
            AddIfAny(counts, BackupTexts.CountTooBig, summary.TooBig, BackupListKind.TooBig);
            AddIfAny(counts, BackupTexts.CountDeletedOnServer, summary.DeletedOnServer, BackupListKind.DeletedOnServer);
            AddIfAny(counts, BackupTexts.CountStillWriting, summary.SkippedStillWriting, BackupListKind.None);
        }

        var showEstimate = !busy && summary is { WaitingBytes: > 0 };
        var tooMuch = showEstimate && roomBytes is { } room && summary!.WaitingBytes > room;

        var block = busy ? null : whyNotStart;
        var checking = block == StartBlock.CheckingAccount; // the account is still looked up: the card says only that (no "No backup yet" next to it)

        var noCameraPhotos = !busy && !checking && choice == BackupChoice.CameraOnly && summary is { NothingInChoice: true };
        if (noCameraPhotos)
        {
            // Never "Backup complete" here: not one camera photo is safe (task 5.2).
            (headline, detail) = (BackupTexts.NoCameraPhotosTitle, BackupTexts.NoCameraPhotosText);
        }

        // While the phone is checked for a new choice there is nothing old to show.
        var checkText = busy ? null : status.Check switch
        {
            ChoiceCheck.Checking => BackupTexts.CheckingPhotos,
            ChoiceCheck.NeedsAccess => BackupTexts.CheckNeedsAccess,
            ChoiceCheck.Failed => BackupTexts.CheckFailed,
            _ => null,
        };
        if (checkText is not null)
        {
            (headline, detail) = (checkText, null);
        }

        var locked = busy || status.Check == ChoiceCheck.Checking;
        var card = permissions.AllowsBackup
            ? new ChoiceCard(
                choice,
                locked,
                busy ? BackupTexts.ChoiceLocked : null,
                choice == BackupChoice.CameraOnly && summary is not null ? BackupTexts.NotBackedUpLine(summary.NotBackedUpAlbums) : null)
            : null;

        return new BackupScreen(
            Headline: checking ? BackupTexts.CheckingAccount : headline,
            Detail: checking ? null : detail,
            Percent: percent,
            CanStart: (!busy || status.IsAutomatic) && whyNotStart is null,
            StartNote: block is null || checking || block == StartBlock.CheckingPhotos ? null : BackupTexts.For(block.Value),
            NeedsPermissions: !permissions.AllowsBackup,
            ShowStop: busy,
            StopEnabled: status.Phase == BackupPhase.Running,
            Counts: counts,
            SendEstimate: showEstimate ? BackupTexts.SendEstimate(summary!.WaitingBytes, roomBytes) : null,
            RoomWarning: tooMuch ? BackupTexts.MoreThanTheRoom : null,
            NotificationsNote: permissions.Notifications ? null : BackupTexts.NotificationsOff,
            ShowBatteryHelp: !busy && summary is { LastRunInterrupted: true },
            Choice: card,
            NoCameraPhotos: noCameraPhotos && checkText is null,
            Auto: auto is null ? null : AutoCard(auto, summary, checkText is null && !noCameraPhotos, time, culture));
    }

    private static AutoBackupCard AutoCard(AutoBackupView auto, BackupSummary? summary, bool numbersAreAboutThePhone, TimeProvider time, CultureInfo culture) =>
        new(
            auto.On,
            !auto.On ? BackupTexts.AutoOffText : auto.WifiOnly ? BackupTexts.AutoOnText : BackupTexts.AutoOnAnyNetworkText,
            summary is null ? null
                : summary.LastFullBackup is { } full ? BackupTexts.LastFullBackup(full, time, culture)
                : BackupTexts.NoFullBackupYet,
            summary is null || !numbersAreAboutThePhone ? null : BackupTexts.WaitingLine(summary.Waiting),
            auto.On && summary is { RanByHand: false } ? BackupTexts.AutoStartsAfterFirst : null);

    private static (string Headline, string? Detail, double? Percent) Running(BackupStatus status)
    {
        if (status.Phase == BackupPhase.Stopping)
        {
            return (BackupTexts.Stopping, null, null);
        }

        if (status.Progress is not { } progress)
        {
            return (status.PauseReason is { } reason ? BackupTexts.Paused(reason) : BackupTexts.StartingBackup, null, null);
        }

        // The pause rules act at once; the engine's report may come a moment later.
        var headline = status.PauseReason is { } paused && progress.Stage != BackupStage.Paused
            ? BackupTexts.Paused(paused)
            : BackupTexts.Stage(progress);

        return (headline, BackupTexts.FileLine(progress), PercentOf(progress));
    }

    private static (string Headline, string? Detail, double? Percent) Idle(BackupStatus status, TimeProvider time, CultureInfo culture)
    {
        var summary = status.Summary;
        var lastResult = status.LastResult;

        if (summary is null)
        {
            return (lastResult?.Message ?? BackupTexts.ReadingList, null, null);
        }

        if (summary.LastRunInterrupted && summary.LastRun is { } killed)
        {
            return (BackupTexts.Interrupted(killed.StartedUtc, time, culture), null, null);
        }

        if (summary.LastRun is not { } last)
        {
            return (lastResult?.Message ?? BackupTexts.NoBackupYet, null, null);
        }

        var ended = last.EndedUtc ?? last.StartedUtc;
        var complete = last.Result == nameof(BackupRunKind.Complete) && summary.Waiting == 0;
        if (summary.LastRunWasBeforeChoice && lastResult is null && !complete)
        {
            // That run was about the other choice: its sentence and its numbers are not about this one.
            return (summary.Waiting > 0 ? BackupTexts.NotBackedUpYet(summary.Waiting) : BackupTexts.LastBackup(ended, time, culture), null, null);
        }

        if (complete && summary.NotAccepted > 0)
        {
            // Everything else is sent, but not everything is on the server: say so (gate 3.9c), with the time in the line under it.
            return (BackupTexts.FinishedWithNotAccepted(summary.NotAccepted), BackupTexts.LastBackup(ended, time, culture), null);
        }

        if (complete)
        {
            return (BackupTexts.Complete(ended, time, culture), null, null);
        }

        // How the last run ended, in its own words: this session's result first (it may say more, for example Android's time limit).
        var how = lastResult?.Message ?? last.Message;
        if (summary.Waiting > 0 && last.Result == nameof(BackupRunKind.Complete))
        {
            how = BackupTexts.LastBackup(ended, time, culture); // "Backup complete." under "3 items not backed up yet" would mislead
        }

        var headline = summary.Waiting > 0 ? BackupTexts.NotBackedUpYet(summary.Waiting) : BackupTexts.LastBackup(ended, time, culture);
        return (headline, how, null);
    }

    private static double? PercentOf(BackupProgress progress)
    {
        if (progress.Stage is BackupStage.Uploading or BackupStage.Fingerprinting && progress.BytesTotal > 0)
        {
            return Math.Clamp(100.0 * progress.BytesDone / progress.BytesTotal, 0, 100);
        }

        if (progress.Stage == BackupStage.Checking && progress.ItemCount > 0)
        {
            return Math.Clamp(100.0 * progress.ItemNumber / progress.ItemCount, 0, 100);
        }

        return null;
    }

    private static void AddIfAny(List<BackupCount> counts, string label, int count, BackupListKind opens)
    {
        if (count > 0)
        {
            counts.Add(new BackupCount(label, count, opens));
        }
    }
}

/// <summary>The backup notification's words (task 3.8c draws them): a title, a line and the bar.</summary>
/// <param name="Percent">0 to 100, or null for a bar that moves with no number (scanning, checking files).</param>
/// <param name="PublicTitle">The only words of the lock-screen version (see <see cref="Public"/>).</param>
public sealed record BackupNotice(string Title, string Text, double? Percent, string PublicTitle = BackupTexts.NotificationPublicRunning)
{
    /// <summary>
    /// The version Android shows on a locked screen (Notification.publicVersion, task 3.8c): one plain title, no file names, no
    /// counts, no sizes and no bar, so a stranger holding the phone learns nothing about the photos.
    /// </summary>
    public BackupNotice Public => new(PublicTitle, "", null, PublicTitle);

    /// <summary>The notification while a backup runs.</summary>
    public static BackupNotice ForRun(BackupStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (status.Phase == BackupPhase.Stopping)
        {
            return new BackupNotice(BackupTexts.NotificationRunning, BackupTexts.Stopping, null);
        }

        if (status.PauseReason is { } reason)
        {
            return new BackupNotice(BackupTexts.NotificationPaused, reason, null);
        }

        if (status.Progress is not { } progress)
        {
            return new BackupNotice(BackupTexts.NotificationRunning, BackupTexts.StartingBackup, null);
        }

        return progress.Stage switch
        {
            BackupStage.Paused => new BackupNotice(BackupTexts.NotificationPaused, progress.Reason ?? BackupTexts.Paused(null), null),
            BackupStage.WaitingForServer => new BackupNotice(BackupTexts.NotificationWaiting, BackupTexts.Stage(progress), null),
            BackupStage.Uploading => new BackupNotice(
                BackupTexts.NotificationRunning,
                progress.FileName is null ? BackupTexts.Stage(progress) : $"{BackupTexts.Stage(progress)} · {progress.FileName}",
                UploadPercent(progress)),
            _ => new BackupNotice(BackupTexts.NotificationRunning, BackupTexts.Stage(progress), null),
        };
    }

    /// <summary>The notification after a run: "Backup complete", or "Backup ended" with the run's own sentence.</summary>
    public static BackupNotice ForEnd(BackupRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsComplete && result.ItemsNotAccepted > 0)
        {
            // Not "Backup complete" when the server did not take everything (gate 3.9c). The lock screen gets the title only (no counts).
            return new BackupNotice(BackupTexts.NotificationFinished, BackupTexts.NotAcceptedNotice(result.ItemsNotAccepted), null, BackupTexts.NotificationFinished);
        }

        return result.IsComplete
            ? new BackupNotice(BackupTexts.NotificationComplete, result.Message, null, BackupTexts.NotificationComplete)
            : new BackupNotice(BackupTexts.NotificationEnded, result.Message, null, BackupTexts.NotificationEnded);
    }

    // Over the files of the batch: the files done plus the part of the current one.
    private static double? UploadPercent(BackupProgress progress)
    {
        if (progress.ItemCount <= 0)
        {
            return null;
        }

        var part = progress.BytesTotal > 0 ? (double)progress.BytesDone / progress.BytesTotal : 0;
        return Math.Clamp(100.0 * (progress.ItemNumber - 1 + part) / progress.ItemCount, 0, 100);
    }
}
