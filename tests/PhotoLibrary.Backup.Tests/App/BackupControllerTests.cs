using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Engine;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 3.8a: "Backup now", Stop and the automatic pauses, with the real engine and the real server, and a pretend phone around them.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class BackupControllerTests
{
    /// <summary>The controller with the real engine and server, a pretend phone around it, and the harness's fake clock.</summary>
    internal sealed class Setup : IAsyncDisposable
    {
        private Setup(EngineHarness harness, Func<EngineHarness, BackupPause, BackupEngine>? engine, Action? fullBackup)
        {
            H = harness;
            Account = new FakeAccount(harness.Target);
            engine ??= (h, pause) => h.NewEngine(h.Kit.Store, pause: pause);
            Controller = new BackupController(
                (pause, _) => Task.FromResult(engine(harness, pause)),
                Account, Server, Permissions, Device, Settings, Host, Locks, harness.Kit.Time, fullBackup: fullBackup);
            Host.Controller = Controller;
        }

        public EngineHarness H { get; }

        public FakeLocks Locks { get; } = new();

        public FakeAccount Account { get; }

        public FakeServerOnline Server { get; } = new();

        public FakePermissions Permissions { get; } = new();

        public FakeDevice Device { get; } = new();

        public FakeSettings Settings { get; } = new();

        public FakeHost Host { get; } = new();

        public BackupController Controller { get; }

        public static async Task<Setup> StartAsync(
            HarnessSettings? settings = null, Func<EngineHarness, BackupPause, BackupEngine>? engine = null, Action? fullBackup = null) =>
            new(await EngineHarness.StartAsync(settings), engine, fullBackup);

        public async Task<BackupRunResult> StartAndWaitAsync()
        {
            Assert.Null(Controller.Start());
            return await Host.Run!.WaitAsync(TimeSpan.FromSeconds(60));
        }

        public async ValueTask DisposeAsync()
        {
            Controller.Dispose();
            if (Host.Run is { } run)
            {
                try
                {
                    await run.WaitAsync(TimeSpan.FromSeconds(30));
                }
                catch (TimeoutException)
                {
                }
            }

            await H.DisposeAsync();
        }
    }

    [Fact]
    public async Task BackupNow_StartsTheService_RunsTheEngine_AndShowsBackupComplete()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        s.H.AddPhoto("b.jpg", seed: 2);

        var result = await s.StartAndWaitAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, s.Host.Starts);
        var status = s.Controller.Status;
        Assert.Equal(BackupPhase.Idle, status.Phase);
        Assert.Equal(BackupRunKind.Complete, status.LastResult!.Kind);
        Assert.Equal(2, status.Summary!.BackedUp); // the counts were read again after the run
        Assert.Equal(0, status.Summary.Waiting);
    }

    [Fact]
    public async Task WithEverything_TheAppBacksUpEveryFolder()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("DCIM/Camera/a.jpg", seed: 1);
        var whatsApp = s.H.AddPhoto("WhatsApp/Media/WhatsApp Images/w.jpg", seed: 2);

        Assert.Equal(2, (await s.Controller.RefreshFromPhoneAsync(default))!.Waiting);
        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);

        Assert.True(await s.H.ServerHasAsync(s.H.BytesOf(whatsApp)));
        Assert.Equal(2, s.Controller.Status.Summary!.BackedUp);
        Assert.Equal(0, s.Controller.Status.Summary.OutsideChoiceCount);
    }

    [Fact]
    public async Task BackupNow_DoesNotStart_WhileTheServerIsOff()
    {
        await using var s = await Setup.StartAsync();
        s.Server.IsOnline = false;

        Assert.Equal(StartBlock.ServerOff, s.Controller.Start());
        Assert.Equal(0, s.Host.Starts);

        s.Server.IsOnline = true;
        Assert.Null(s.Controller.WhyNotStart()); // allowed again by itself, no restart of the app
    }

    [Fact]
    public async Task BackupNow_DoesNotStart_WithOnlySomePhotosAllowed()
    {
        await using var s = await Setup.StartAsync();
        s.Permissions.Now = s.Permissions.Now with { Photos = PhotoAccess.SelectedOnly };

        Assert.Equal(StartBlock.OnlySomePhotos, s.Controller.Start());
        Assert.Equal(0, s.Host.Starts);
    }

    [Fact]
    public async Task BackupNow_DoesNotStart_WithoutThePhotoLocationPermission()
    {
        await using var s = await Setup.StartAsync();
        s.Permissions.Now = s.Permissions.Now with { PhotoLocation = false };

        Assert.Equal(StartBlock.LocationNotAllowed, s.Controller.Start());
        Assert.Equal(0, s.Host.Starts);
    }

    [Fact]
    public async Task BackupNow_StillStarts_WithNotificationsOff()
    {
        await using var s = await Setup.StartAsync();
        s.Permissions.Now = s.Permissions.Now with { Notifications = false };
        s.H.AddPhoto("a.jpg", seed: 1);

        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);
    }

    [Fact]
    public async Task BackupNow_IsRefused_WhileABackupRuns()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1, size: 200_000);
        s.H.Folder.SlowReads("a.jpg", TimeSpan.FromMilliseconds(300));

        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(() => s.Controller.Status.Phase == BackupPhase.Running, "the run to start");

        Assert.Equal(StartBlock.AlreadyRunning, s.Controller.Start());
        Assert.Equal(BackupRunKind.AlreadyRunning, (await s.Controller.RunAsync(CancellationToken.None)).Kind); // a second service start too
        Assert.Equal(1, s.Host.Starts);

        s.Controller.Stop();
        await s.Host.Run!;
    }

    [Fact]
    public async Task ServiceAndroidRefusesToStart_EndsWithAPlainSentence()
    {
        await using var s = await Setup.StartAsync();
        s.Host.Refuse = new InvalidOperationException("Android did not allow it.");

        Assert.Null(s.Controller.Start());

        var status = s.Controller.Status;
        Assert.Equal(BackupPhase.Idle, status.Phase);
        Assert.Equal(BackupRunKind.Failed, status.LastResult!.Kind);
        Assert.Equal("The backup could not start: Android did not allow it.", status.LastResult.Message);
    }

    [Fact]
    public async Task Stop_EndsTheRun_AndTheNextBackupGoesOnFromThere()
    {
        await using var s = await Setup.StartAsync();
        for (var i = 1; i <= 3; i++)
        {
            s.H.AddPhoto($"p{i}.jpg", seed: i, size: 50_000);
        }

        s.H.Folder.SlowReads("p2.jpg", TimeSpan.FromMilliseconds(300));
        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(() => s.Controller.Status.Progress is not null, "the first progress report");

        s.Controller.Stop();
        Assert.Equal(BackupPhase.Stopping, s.Controller.Status.Phase);
        Assert.Equal(BackupRunKind.Stopped, (await s.Host.Run!).Kind);
        Assert.Equal(BackupTexts.Stopped, s.Controller.Status.LastResult!.Message);

        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);
        Assert.Equal(3, s.Controller.Status.Summary!.BackedUp);
    }

    [Fact]
    public async Task AndroidTimeLimit_StopsCleanly_AndSaysSoOnTheScreen()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1, size: 200_000);
        s.H.Folder.SlowReads("a.jpg", TimeSpan.FromMilliseconds(300));
        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(() => s.Controller.Status.Phase == BackupPhase.Running, "the run to start");

        s.Controller.Stop(StopReason.AndroidTimeLimit);
        var result = await s.Host.Run!;

        Assert.Equal(BackupRunKind.Stopped, result.Kind);
        Assert.Equal(BackupTexts.StoppedByAndroidTimeLimit, result.Message);
        Assert.Equal(BackupTexts.StoppedByAndroidTimeLimit, s.Controller.Status.LastResult!.Message);
    }

    [Fact]
    public async Task AndroidEndingTheService_StopsTheRun()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1, size: 200_000);
        s.H.Folder.SlowReads("a.jpg", TimeSpan.FromMilliseconds(300));
        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(() => s.Controller.Status.Phase == BackupPhase.Running, "the run to start");

        s.Host.EndService();

        Assert.Equal(BackupRunKind.Stopped, (await s.Host.Run!).Kind);
        Assert.Equal(BackupPhase.Idle, s.Controller.Status.Phase);
    }

    [Fact]
    public async Task MobileData_WithWifiOnly_PausesTheBackup_AndWifiLetsItGoOn()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        s.Device.Current = s.Device.Current with { Network = NetworkKind.Metered };
        Assert.Equal(BackupTexts.PausedWaitingForWifi, s.Controller.Status.PauseReason); // known before any backup

        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(
            () => s.Controller.Status.Progress?.Stage == BackupStage.Paused, "the engine to report the pause");
        Assert.Equal(0, s.H.UploadStarts);
        Assert.Equal(BackupTexts.PausedWaitingForWifi, s.Controller.Status.Progress!.Reason);

        s.Device.Current = s.Device.Current with { Network = NetworkKind.Unmetered };

        Assert.Equal(BackupRunKind.Complete, (await s.Host.Run!.WaitAsync(TimeSpan.FromSeconds(60))).Kind);
        Assert.Null(s.Controller.Status.PauseReason);
    }

    [Fact]
    public async Task MobileDataAllowed_DoesNotPause()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        s.Device.Current = s.Device.Current with { Network = NetworkKind.Metered };

        s.Controller.WifiOnly = false;

        Assert.False(s.Settings.WifiOnly); // saved
        Assert.Null(s.Controller.Status.PauseReason);
        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);
    }

    [Fact]
    public async Task LowBattery_PausesTheBackup_AndChargingLetsItGoOn()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        s.Device.Current = new DeviceConditions(NetworkKind.Unmetered, BatteryPercent: 12, Charging: false);

        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(
            () => s.Controller.Status.Progress?.Stage == BackupStage.Paused, "the engine to report the pause");
        Assert.Equal(BackupTexts.PausedLowBattery, s.Controller.Status.PauseReason);

        s.Device.Current = s.Device.Current with { Charging = true };

        Assert.Equal(BackupRunKind.Complete, (await s.Host.Run!.WaitAsync(TimeSpan.FromSeconds(60))).Kind);
    }

    [Fact]
    public async Task StopAndWait_EndsTheBackupBeforeLogOut()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1, size: 200_000);
        s.H.Folder.SlowReads("a.jpg", TimeSpan.FromMilliseconds(300));
        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(() => s.Controller.Status.Phase == BackupPhase.Running, "the run to start");

        await s.Controller.StopAndWaitAsync(StopReason.LoggingOut, CancellationToken.None);

        Assert.Equal(BackupPhase.Idle, s.Controller.Status.Phase);
        Assert.True(s.Host.Run!.IsCompleted);
    }

    [Fact]
    public async Task StopAndWait_WhenNothingRuns_ReturnsAtOnce()
    {
        await using var s = await Setup.StartAsync();

        await s.Controller.StopAndWaitAsync(StopReason.LoggingOut, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(BackupPhase.Idle, s.Controller.Status.Phase);
    }

    [Fact]
    public async Task LoggedOutBeforeTheServiceStarted_EndsCalmly_AndSendsNothing()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        s.Account.Current = null;

        var result = await s.Controller.RunAsync(CancellationToken.None);

        Assert.Equal(BackupRunKind.LoginEnded, result.Kind);
        Assert.Equal(BackupTexts.NotLoggedIn, result.Message);
        Assert.Equal(0, s.H.UploadStarts);
        Assert.Equal(BackupPhase.Idle, s.Controller.Status.Phase);
    }

    [Fact]
    public async Task BackUpAgain_IsRefused_WhileTheServerIsOff()
    {
        await using var s = await Setup.StartAsync();
        s.Server.IsOnline = false;

        var answer = await s.Controller.BackUpAgainAsync(["ab"], CancellationToken.None);

        Assert.False(answer.Ok);
        Assert.Equal(BackupTexts.NeedsTheServer, answer.Message);
    }

    [Fact]
    public async Task BackUpAgain_PutsAPhotoDeletedForeverBack_ForTheNextBackup()
    {
        await using var s = await Setup.StartAsync();
        var id = s.H.AddPhoto("a.jpg", seed: 1);
        await s.H.AddDeletedForeverOnServerAsync(Remote.Photos.Hash(s.H.BytesOf(id)));
        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);
        Assert.Equal(1, s.Controller.Status.Summary!.DeletedOnServer);
        var deleted = await s.Controller.ListAsync(BackupItemState.DeletedOnServer, CancellationToken.None);

        var answer = await s.Controller.BackUpAgainAsync([deleted[0].Sha256!], CancellationToken.None);

        Assert.True(answer.Ok);
        Assert.Equal("1 item will be backed up at the next Backup now.", answer.Message);
        Assert.Equal(1, s.Controller.Status.Summary!.Waiting);
        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);
        Assert.True(await s.H.ServerHasAsync(s.H.BytesOf(id)));
    }

    [Fact]
    public async Task ListButtons_AreRefused_WhileABackupRuns()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1, size: 200_000);
        s.H.Folder.SlowReads("a.jpg", TimeSpan.FromMilliseconds(300));
        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(() => s.Controller.Status.Phase == BackupPhase.Running, "the run to start");

        Assert.Equal(BackupTexts.WaitUntilTheBackupEnds, (await s.Controller.TryAgainAsync(null, CancellationToken.None)).Message);
        Assert.Equal(BackupTexts.WaitUntilTheBackupEnds, (await s.Controller.BackUpAgainAsync(["ab"], CancellationToken.None)).Message);

        s.Controller.Stop();
        await s.Host.Run!;
    }

    [Fact]
    public async Task Changed_Rings_ForProgressAndTheEnd()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        var rings = 0;
        s.Controller.Changed += () => Interlocked.Increment(ref rings);

        await s.StartAndWaitAsync();

        Assert.True(rings >= 3, $"rang {rings} times"); // starting, progress, idle (and the counts)
    }
}
