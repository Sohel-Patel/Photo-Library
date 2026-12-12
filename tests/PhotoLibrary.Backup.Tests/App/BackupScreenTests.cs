using System.Globalization;

using Microsoft.Extensions.Time.Testing;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 3.8a: what the Backup tab and the notification say (plain C#, a fixed clock and a fixed time format).</summary>
public sealed class BackupScreenTests
{
    // "Now" is 11 Dec 2026, 16:00 UTC; the phone's time zone is UTC; times are written like "14:20".
    private static readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 11, 16, 0, 0, TimeSpan.Zero));
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-GB");
    private static readonly PermissionSnapshot AllAllowed = new(PhotoAccess.All, PhotoLocation: true, Notifications: true);
    private static readonly DateTimeOffset At1420 = new(2026, 12, 11, 14, 20, 0, TimeSpan.Zero);

    private static BackupRunInfo Run(string? result, DateTimeOffset? ended, string? message = null) =>
        new(1, "server", "admin", At1420.AddMinutes(-5), ended, result, message, 0, 0, 0);

    private static BackupSummary Summary(int backedUp = 10, int waiting = 0, BackupRunInfo? lastRun = null, long waitingBytes = 0, bool interrupted = false,
        int notAccepted = 0, int tooBig = 0, int deleted = 0, int stillWriting = 0) =>
        new(backedUp, waiting, notAccepted, 0, tooBig, deleted, stillWriting, lastRun, waitingBytes, interrupted);

    private static BackupStatus Idle(BackupSummary? summary, BackupRunResult? last = null) => new(BackupPhase.Idle, null, last, summary, null);

    private static BackupScreen Screen(BackupStatus status, StartBlock? block = null, PermissionSnapshot? permissions = null, long? room = null) =>
        BackupScreen.From(status, block, permissions ?? AllAllowed, room, Time, Culture);

    [Fact]
    public void WhileTheAccountIsChecked_TheCardSaysOnlyChecking_AndBackupNowIsOff()
    {
        var screen = Screen(Idle(Summary(backedUp: 0, waiting: 7)), StartBlock.CheckingAccount);

        Assert.Equal("Checking…", screen.Headline);
        Assert.Null(screen.Detail);
        Assert.Null(screen.StartNote); // not the same words twice, and no "No backup yet" next to it
        Assert.False(screen.CanStart);
    }

    [Fact]
    public void CompleteRun_SaysBackupComplete_WithTheTime()
    {
        var screen = Screen(Idle(Summary(lastRun: Run("Complete", At1420))));

        Assert.Equal("Backup complete · last backup at 14:20", screen.Headline);
        Assert.Null(screen.Detail);
        Assert.True(screen.CanStart);
        Assert.False(screen.ShowStop);
    }

    [Fact]
    public void NoRunYet_InvitesToStart()
    {
        Assert.Equal(BackupTexts.NoBackupYet, Screen(Idle(Summary(backedUp: 0))).Headline);
        Assert.Equal(BackupTexts.ReadingList, Screen(Idle(null)).Headline);
    }

    [Fact]
    public void ItemsWaiting_SaysHowManyAreNotBackedUpYet_AndHowTheLastRunEnded()
    {
        var screen = Screen(Idle(Summary(waiting: 312, lastRun: Run("ServerOff", At1420, "Your server did not answer for 30 minutes."))));

        Assert.Equal("312 items not backed up yet", screen.Headline);
        Assert.Equal("Your server did not answer for 30 minutes.", screen.Detail);
    }

    [Fact]
    public void AndroidTimeLimit_IsTheSentenceShown_InsteadOfThePlainStop()
    {
        var summary = Summary(waiting: 5, lastRun: Run("Stopped", At1420, BackupTexts.Stopped));
        var screen = Screen(Idle(summary, new BackupRunResult(BackupRunKind.Stopped, BackupTexts.StoppedByAndroidTimeLimit)));

        Assert.Equal(BackupTexts.StoppedByAndroidTimeLimit, screen.Detail);
        Assert.False(screen.ShowBatteryHelp); // the time limit is not the battery manager
    }

    [Fact]
    public void KilledRun_SaysItWasStopped_AndShowsTheBatteryHelp()
    {
        var screen = Screen(Idle(Summary(waiting: 3, lastRun: Run(null, null), interrupted: true)));

        Assert.Equal(
            "The backup that started at 14:15 was stopped before it ended. Tap Backup now to continue: it goes on where it stopped.",
            screen.Headline);
        Assert.True(screen.ShowBatteryHelp);
        Assert.True(screen.CanStart);
    }

    [Fact]
    public void BatteryHelp_IsNotShown_AfterANormalStopOrWhileRunning()
    {
        Assert.False(Screen(Idle(Summary(waiting: 3, lastRun: Run("Stopped", At1420)))).ShowBatteryHelp);

        var running = new BackupStatus(BackupPhase.Running, null, null, Summary(interrupted: true, lastRun: Run(null, null)), null);
        Assert.False(Screen(running).ShowBatteryHelp);
    }

    [Fact]
    public void Sending_ShowsTheStage_TheFile_TheSizes_TheSpeed_AndTheBar()
    {
        var progress = new BackupProgress(BackupStage.Uploading, 34, 512, "IMG_2041.jpg",
            BytesDone: 1_288_490_189, BytesTotal: 4L * 1024 * 1024 * 1024, RunBytesSent: 0, BytesPerSecond: 3.4 * 1024 * 1024, Reason: null);
        var screen = Screen(new BackupStatus(BackupPhase.Running, progress, null, Summary(), null));

        Assert.Equal("Sending 34 of 512", screen.Headline);
        Assert.Equal("IMG_2041.jpg · 1.2 GB of 4 GB · 3.4 MB/s", screen.Detail);
        Assert.Equal(30.0, screen.Percent!.Value, precision: 0);
        Assert.True(screen.ShowStop);
        Assert.True(screen.StopEnabled);
        Assert.False(screen.CanStart);
        Assert.Null(screen.StartNote); // no "why not" text while a backup runs
        Assert.Null(screen.SendEstimate);
    }

    [Fact]
    public void Stopping_SaysSo_AndTheStopButtonCannotBeTappedAgain()
    {
        var screen = Screen(new BackupStatus(BackupPhase.Stopping, null, null, Summary(), null));

        Assert.Equal(BackupTexts.Stopping, screen.Headline);
        Assert.True(screen.ShowStop);
        Assert.False(screen.StopEnabled);
    }

    [Fact]
    public void PauseRule_IsShownAtOnce_EvenBeforeTheEngineReports()
    {
        var progress = new BackupProgress(BackupStage.Uploading, 1, 2, "a.jpg", 10, 100, 10, 0, null);
        var screen = Screen(new BackupStatus(BackupPhase.Running, progress, null, Summary(), BackupTexts.PausedWaitingForWifi));

        Assert.Equal("Paused: Waiting for Wi-Fi", screen.Headline);
    }

    [Fact]
    public void ServerOff_DisablesBackupNow_WithACalmSentence()
    {
        var screen = Screen(Idle(Summary(lastRun: Run("Complete", At1420))), StartBlock.ServerOff);

        Assert.False(screen.CanStart);
        Assert.Equal("Backup now works when your server is on.", screen.StartNote);
        Assert.False(screen.NeedsPermissions);
    }

    [Fact]
    public void MissingPermission_ShowsTheSetUpCard()
    {
        var onlySome = AllAllowed with { Photos = PhotoAccess.SelectedOnly };
        var screen = Screen(Idle(Summary()), StartBlock.OnlySomePhotos, onlySome);

        Assert.True(screen.NeedsPermissions);
        Assert.Equal(BackupTexts.OnlySomePhotos, screen.StartNote);
    }

    [Fact]
    public void NotificationsOff_ShowsANote_ButBackupNowStaysOn()
    {
        var screen = Screen(Idle(Summary()), permissions: AllAllowed with { Notifications = false });

        Assert.Equal(BackupTexts.NotificationsOff, screen.NotificationsNote);
        Assert.True(screen.CanStart);
        Assert.False(screen.NeedsPermissions);
    }

    [Fact]
    public void ItemsWaiting_ShowHowMuchIsToSend_AndTheRoom()
    {
        var summary = Summary(waiting: 40, waitingBytes: (long)(3.2 * 1024 * 1024 * 1024));

        var fits = Screen(Idle(summary), room: 40L * 1024 * 1024 * 1024);
        Assert.Equal("About 3.2 GB to send · the server has room for 40 GB", fits.SendEstimate);
        Assert.Null(fits.RoomWarning);

        var tooMuch = Screen(Idle(summary), room: 1024L * 1024 * 1024);
        Assert.Equal(BackupTexts.MoreThanTheRoom, tooMuch.RoomWarning);

        Assert.Equal("About 3.2 GB to send", Screen(Idle(summary)).SendEstimate); // room not known
    }

    [Fact]
    public void ZeroCounts_AreHidden_ExceptBackedUpAndWaiting()
    {
        var plain = Screen(Idle(Summary(backedUp: 5)));
        Assert.Equal(["Backed up", "Waiting"], plain.Counts.Select(c => c.Label));

        var all = Screen(Idle(Summary(backedUp: 5, notAccepted: 1, tooBig: 2, deleted: 3, stillWriting: 4)));
        Assert.Equal(
            ["Backed up", "Waiting", "Not accepted", "Too big", "Deleted on the server", "Still being written"],
            all.Counts.Select(c => c.Label));
        Assert.Equal(BackupListKind.DeletedOnServer, all.Counts.Single(c => c.Label == "Deleted on the server").Opens);
    }

    [Theory]
    [InlineData(0L, "0 MB")]
    [InlineData(1_000L, "0.1 MB")]
    [InlineData(2_516_582L, "2.4 MB")]
    [InlineData(838_860_800L, "800 MB")]
    [InlineData(5_798_205_850L, "5.4 GB")]
    [InlineData(13_207_024_435L, "12 GB")] // from 10 GB on: whole GB, like the Settings page
    [InlineData(128_849_018_880L, "120 GB")]
    public void Sizes_AreWrittenLikeTheRestOfTheApp(long bytes, string text)
    {
        Assert.Equal(text, BackupTexts.Size(bytes));
    }

    [Fact]
    public void Times_SayToday_Yesterday_OrTheDate()
    {
        Assert.Equal("at 14:20", BackupTexts.When(At1420, Time, Culture));
        Assert.Equal("yesterday at 14:20", BackupTexts.When(At1420.AddDays(-1), Time, Culture));
        Assert.Equal("on 5 Dec at 14:20", BackupTexts.When(At1420.AddDays(-6), Time, Culture));
        Assert.Equal("on 5 Dec 2025 at 14:20", BackupTexts.When(At1420.AddDays(-371), Time, Culture));
    }

    [Fact]
    public void Questions_AndAnswers_SayOneOrMany()
    {
        Assert.Equal("1 item will be backed up at the next Backup now.", BackupTexts.WillBeBackedUp(1));
        Assert.Equal("1,204 items will be backed up at the next Backup now.", BackupTexts.WillBeBackedUp(1204));
        Assert.Contains("You deleted it forever", BackupTexts.BackUpAgainQuestion(1), StringComparison.Ordinal);
        Assert.Contains("Back up 3 items again? You deleted them forever", BackupTexts.BackUpAgainQuestion(3), StringComparison.Ordinal);
    }

    [Fact]
    public void Notification_WhileSending_ShowsTheFile_AndABarOverTheWholeBatch()
    {
        var progress = new BackupProgress(BackupStage.Uploading, 2, 4, "IMG_1.jpg", 50, 100, 0, 0, null);

        var notice = BackupNotice.ForRun(new BackupStatus(BackupPhase.Running, progress, null, null, null));

        Assert.Equal("Backing up photos", notice.Title);
        Assert.Equal("Sending 2 of 4 · IMG_1.jpg", notice.Text);
        Assert.Equal(37.5, notice.Percent); // 1 file done + half of the second, of 4
    }

    [Fact]
    public void Notification_WhilePausedOrWaiting_SaysWhy()
    {
        var paused = BackupNotice.ForRun(new BackupStatus(BackupPhase.Running, null, null, null, BackupTexts.PausedLowBattery));
        Assert.Equal("Backup paused", paused.Title);
        Assert.Equal(BackupTexts.PausedLowBattery, paused.Text);

        var waiting = new BackupProgress(BackupStage.WaitingForServer, 0, 0, null, 0, 0, 0, 0, null);
        Assert.Equal("Backup is waiting for the server", BackupNotice.ForRun(new BackupStatus(BackupPhase.Running, waiting, null, null, null)).Title);
    }

    [Fact]
    public void Notification_OnTheLockScreen_ShowsNoFileNameNoCountAndNoSize()
    {
        var sending = new BackupProgress(BackupStage.Uploading, 34, 512, "IMG_2041.jpg", 1_288_490_189, 4L * 1024 * 1024 * 1024, 0, 3.4 * 1024 * 1024, null);
        var notices = new[]
        {
            BackupNotice.ForRun(new BackupStatus(BackupPhase.Running, sending, null, null, null)),
            BackupNotice.ForRun(new BackupStatus(BackupPhase.Running, sending, null, null, BackupTexts.PausedWaitingForWifi)),
            BackupNotice.ForRun(new BackupStatus(BackupPhase.Starting, null, null, null, null)),
        };

        foreach (var notice in notices)
        {
            var onLockScreen = notice.Public;
            Assert.Equal("Backing up photos…", onLockScreen.Title);
            Assert.Equal("", onLockScreen.Text);
            Assert.Null(onLockScreen.Percent);
            Assert.DoesNotContain("IMG", onLockScreen.Title, StringComparison.Ordinal);
            Assert.DoesNotMatch("[0-9]", onLockScreen.Title); // no count, no size
        }

        // At the end: only "Backup complete" / "Backup ended", never the run's own sentence (it can name files or counts).
        var ended = BackupNotice.ForEnd(new BackupRunResult(BackupRunKind.NotComplete, "3 items not backed up yet: IMG_1.jpg ..."));
        Assert.Equal("Backup ended", ended.Public.Title);
        Assert.Equal("", ended.Public.Text);
        Assert.Equal("Backup complete", BackupNotice.ForEnd(new BackupRunResult(BackupRunKind.Complete, "Backup complete: 12 items.")).Public.Title);
    }

    [Fact]
    public void Notification_AtTheEnd_SaysCompleteOrEnded()
    {
        Assert.Equal("Backup complete", BackupNotice.ForEnd(new BackupRunResult(BackupRunKind.Complete, "Backup complete.")).Title);

        var ended = BackupNotice.ForEnd(new BackupRunResult(BackupRunKind.ServerOff, "Your server did not answer."));
        Assert.Equal("Backup ended", ended.Title);
        Assert.Equal("Your server did not answer.", ended.Text);
    }
}
