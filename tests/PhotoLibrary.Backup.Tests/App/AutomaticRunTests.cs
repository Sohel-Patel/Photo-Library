using System.Globalization;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Tests.Engine;

using Setup = PhotoLibrary.Backup.Tests.App.BackupControllerTests.Setup;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 5.3b: the short automatic runs, with the real engine and the real server.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class AutomaticRunTests
{
    private static readonly TimeSpan EightMinutes = TimeSpan.FromMinutes(8);

    // Shorter than the 60 seconds in which a silent piece is given up, so only the end of the run's time can end it.
    private static readonly TimeSpan ShortTime = TimeSpan.FromSeconds(30);

    private static Task<BackupRunResult> RunAsync(Setup s, TimeSpan? limit = null, CancellationToken jobToken = default) =>
        s.Controller.RunAutomaticAsync(limit ?? EightMinutes, jobToken).WaitAsync(TimeSpan.FromSeconds(60));

    // The server's own count of the bytes that arrived is not needed: what the phone sent says whether a piece went twice.
    private static List<long> OffsetsSent(Setup s) => [.. s.H.Faults.Seen.Where(r => r.Method == "PATCH").Select(r => r.UploadOffset!.Value)];

    // Stops the run in some way as soon as this many pieces of 20,000 bytes have begun.
    private static void AtPiece(Setup s, int number, Action act)
    {
        var seen = 0;
        s.H.Faults.OnRequest = (method, _) =>
        {
            if (method == "PATCH" && ++seen == number)
            {
                act();
            }
        };
    }

    [Fact]
    public async Task AutomaticRun_BacksUpEverything_WithoutTheForegroundService()
    {
        await using var s = await Setup.StartAsync();
        var a = s.H.AddPhoto("a.jpg", seed: 1);

        var result = await RunAsync(s);

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.True(await s.H.ServerHasAsync(s.H.BytesOf(a)));
        Assert.Equal(0, s.Host.Starts);
        Assert.Equal(BackupController.AutomaticLockLimit, s.Locks.Limit);
        s.Locks.AssertTakenOnceAndReleasedOnce();
        Assert.False(s.Controller.Status.IsAutomatic);
        Assert.Equal(RunStarter.Automatic, (await s.H.Kit.Store.ListRunsAsync(1, default))[0].StartedBy);
    }

    [Fact]
    public async Task AutomaticRun_AndBackupNow_NeverRunTogether()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("slow.jpg", seed: 1, size: 200_000);
        s.H.Folder.SlowReads("slow.jpg", TimeSpan.FromMilliseconds(50));
        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(() => s.Controller.Status.Phase == BackupPhase.Running, "Backup now to run");

        Assert.Equal(BackupRunKind.AlreadyRunning, (await RunAsync(s)).Kind);
        Assert.Null(await s.Controller.LookOnThePhoneAsync(default));

        Assert.Equal(BackupRunKind.Complete, (await s.Host.Run!.WaitAsync(TimeSpan.FromSeconds(60))).Kind);
        Assert.Equal(1, s.H.UploadStarts);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task BackupNow_TakesOverAnAutomaticRun_AndGoesOnFromTheSameByte()
    {
        await using var s = await Setup.StartAsync();
        var video = s.H.AddPhoto("big.jpg", seed: 1, size: 200_000);
        StartBlock? block = StartBlock.ServerOff;
        AtPiece(s, 4, () => block = s.Controller.Start());

        var automatic = await RunAsync(s);
        var byHand = await s.Host.Run!.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Null(block);
        Assert.Equal(BackupRunKind.TimeIsUp, automatic.Kind);
        Assert.Equal(BackupRunKind.Complete, byHand.Kind);
        Assert.True(await s.H.ServerHasAsync(s.H.BytesOf(video)));
        Assert.Equal(1, s.H.UploadStarts);
        Assert.Single(OffsetsSent(s), offset => offset == 0); // it did not begin again
        Assert.Equal(BackupPhase.Idle, s.Controller.Status.Phase);
        Assert.Equal(BackupRunKind.Complete, s.Controller.Status.LastResult!.Kind); // the end of the short run did not hide the normal one
        Assert.Equal(2, s.Locks.Acquires);
        Assert.Equal(2, s.Locks.Releases);
        Assert.Equal(0, s.Locks.Mistakes);
        Assert.Null(s.Locks.Limit); // the normal backup may take longer than 10 minutes
    }

    [Fact]
    public async Task DuringAnAutomaticRun_TheTabOffersStopAndBackupNow()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("big.jpg", seed: 1, size: 100_000);
        BackupScreen? screen = null;
        AtPiece(s, 2, () => screen = BackupScreen.From(
            s.Controller.Status, s.Controller.WhyNotStart(), s.Permissions.Now, null, s.H.Kit.Time, CultureInfo.InvariantCulture));

        await RunAsync(s);

        Assert.True(screen!.ShowStop);
        Assert.True(screen.CanStart);
    }

    [Fact]
    public async Task ServerOff_EndsAtOnce_WithoutWaiting()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        s.H.Faults.ServerDown = true;

        var result = await RunAsync(s); // the clock does not move, so any waiting would never end

        Assert.Equal(BackupRunKind.ServerOff, result.Kind);
        Assert.Equal(BackupTexts.ServerOffGoesOnLater, result.Message);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task WifiGone_EndsAtOnce_WithoutWaiting()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        s.Device.Current = new DeviceConditions(NetworkKind.Metered, BatteryPercent: 80, Charging: false);
        var before = s.H.Faults.Seen.Count; // the setup's own question

        Assert.Equal(BackupRunKind.Paused, (await RunAsync(s)).Kind);

        Assert.Equal(before, s.H.Faults.Seen.Count);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task TimeIsUp_StopsCleanly_AndTheNextRunGoesOn()
    {
        await using var s = await Setup.StartAsync();
        var video = s.H.AddPhoto("big.jpg", seed: 1, size: 200_000);
        AtPiece(s, 4, () => s.H.Kit.Time.Advance(ShortTime));

        var first = await RunAsync(s, ShortTime);
        s.H.Faults.OnRequest = null;
        var second = await RunAsync(s, ShortTime);

        Assert.Equal(BackupRunKind.TimeIsUp, first.Kind);
        Assert.Equal(BackupRunKind.Complete, second.Kind);
        Assert.Equal(1, s.H.UploadStarts);
        Assert.Single(OffsetsSent(s), offset => offset == 0);
        Assert.True(await s.H.ServerHasAsync(s.H.BytesOf(video)));
    }

    [Fact]
    public async Task TimeIsUp_IsNeverCalledComplete()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("big.jpg", seed: 1, size: 200_000);
        AtPiece(s, 2, () => s.H.Kit.Time.Advance(ShortTime));

        var result = await RunAsync(s, ShortTime);

        Assert.False(result.IsComplete);
        var screen = BackupScreen.From(s.Controller.Status, null, s.Permissions.Now, null, s.H.Kit.Time, CultureInfo.InvariantCulture);
        Assert.Equal(BackupTexts.NotBackedUpYet(1), screen.Headline);
        Assert.Equal(BackupTexts.GoesOnLater, screen.Detail);
        Assert.False(screen.ShowBatteryHelp);
        Assert.Null((await s.H.Kit.Store.LastFullBackupAsync(s.H.Target, default)));
    }

    [Fact]
    public async Task KilledAutomaticRun_DoesNotShowTheBatteryCard()
    {
        await using var s = await Setup.StartAsync();
        await s.H.Kit.Store.BeginRunAsync(s.H.Target, default, RunStarter.Automatic); // the app is killed during it

        Assert.False((await s.H.Engine.GetSummaryAsync(default)).LastRunInterrupted);
        await s.H.Kit.Store.BeginRunAsync(s.H.Target, default); // the next run closes it
        Assert.Equal(nameof(BackupRunKind.TimeIsUp), (await s.H.Kit.Store.ListRunsAsync(2, default))[1].Result);

        await s.H.Kit.Store.BeginRunAsync(s.H.Target, default); // and a killed backup by hand is still "interrupted"
        Assert.Equal(BackupSummary.InterruptedResult, (await s.H.Kit.Store.ListRunsAsync(2, default))[1].Result);
    }

    [Fact]
    public async Task TheTabKnowsTheLastFullBackup_OfThisServerAndAccountOnly()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        await RunAsync(s);

        var summary = await s.H.Engine.GetSummaryAsync(default);
        Assert.NotNull(summary.LastFullBackup);
        Assert.False(summary.RanByHand); // an automatic run is not "Backup now"

        await s.H.Kit.Store.BindTargetAsync(new BackupTarget("another-server", s.H.Target.UserName), default);
        Assert.Null((await s.H.Engine.GetSummaryAsync(default)).LastFullBackup);
    }

    [Fact]
    public async Task StoppedByAndroid_LetsTheLocksGo()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("big.jpg", seed: 1, size: 200_000);
        using var job = new CancellationTokenSource();
        AtPiece(s, 2, job.Cancel);

        Assert.Equal(BackupRunKind.TimeIsUp, (await RunAsync(s, jobToken: job.Token)).Kind);

        s.Locks.AssertTakenOnceAndReleasedOnce();
        Assert.Equal(BackupPhase.Idle, s.Controller.Status.Phase);
    }

    [Fact]
    public async Task SwitchingItOff_StopsAnAutomaticRun_ButNotABackupByHand()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("big.jpg", seed: 1, size: 100_000);
        AtPiece(s, 2, s.Controller.StopAutomatic);

        Assert.Equal(BackupRunKind.Stopped, (await RunAsync(s)).Kind);
        AtPiece(s, 1, s.Controller.StopAutomatic);
        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);
    }

    [Fact]
    public async Task BigVideo_ArrivesInManyShortRuns_AndIsSentOnce()
    {
        await using var s = await Setup.StartAsync();
        var video = s.H.AddPhoto("big.jpg", seed: 1, size: 400_000);
        var runs = 0;
        BackupRunResult result;
        do
        {
            AtPiece(s, 4, () => s.H.Kit.Time.Advance(ShortTime));
            result = await RunAsync(s, ShortTime);
            Assert.True(++runs < 30, "It never arrives.");
        }
        while (result.Kind == BackupRunKind.TimeIsUp);

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.True(runs > 3, $"Only {runs} runs.");
        Assert.True(await s.H.ServerHasAsync(s.H.BytesOf(video)));
        Assert.Equal(1, s.H.UploadStarts);
        Assert.Equal(1, await s.H.ServerAssetCountAsync());
        Assert.Equal(OffsetsSent(s).Order(), OffsetsSent(s)); // never back to an earlier byte
    }

    [Fact]
    public async Task LogOut_WaitsForTheAutomaticRun()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("big.jpg", seed: 1, size: 200_000);
        Task? logOut = null;
        AtPiece(s, 2, () => logOut = s.Controller.StopAndWaitAsync(StopReason.LoggingOut, CancellationToken.None));

        var result = await RunAsync(s);
        await logOut!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(BackupRunKind.Stopped, result.Kind);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task LookingOnThePhone_AsksTheServerNothing_AndCountsOnlyTheChoice()
    {
        await using var s = await Setup.StartAsync();
        s.Settings.Choice = BackupChoice.CameraOnly;
        s.H.AddPhoto("DCIM/Camera/a.jpg", seed: 1);
        s.H.AddPhoto("WhatsApp/Media/WhatsApp Images/w.jpg", seed: 2);
        var since = s.H.Kit.Time.GetUtcNow();
        var before = s.H.Faults.Seen.Count; // the setup's own question

        var work = await s.Controller.LookOnThePhoneAsync(default);
        s.H.Kit.Time.Advance(TimeSpan.FromDays(2));
        var later = await s.Controller.LookOnThePhoneAsync(default);

        Assert.Equal(new WaitingWork(1, since, null), work);
        Assert.Equal(work, later); // it still waits since the first look
        Assert.Equal(before, s.H.Faults.Seen.Count);
    }

    [Fact]
    public async Task AfterAFullBackup_NothingWaits_AndItsTimeIsKnown()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        Assert.False(await s.Controller.HasRunByHandAsync(default));
        await RunAsync(s);
        Assert.False(await s.Controller.HasRunByHandAsync(default)); // an automatic run does not count as "tapped once"
        await s.StartAndWaitAsync();

        var work = await s.Controller.LookOnThePhoneAsync(default);

        Assert.Equal(new WaitingWork(0, null, s.H.Kit.Time.GetUtcNow()), work);
        Assert.True(await s.Controller.HasRunByHandAsync(default));
    }

    [Fact]
    public async Task OtherAccount_EverythingWaitsAgain()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        await s.StartAndWaitAsync();
        s.Account.Current = s.H.Target with { UserName = "somebody-else" };

        Assert.Equal(1, (await s.Controller.LookOnThePhoneAsync(default))!.Count);
        Assert.False(await s.Controller.HasRunByHandAsync(default));
    }
}
