using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Tests.Engine;

using Setup = PhotoLibrary.Backup.Tests.App.BackupControllerTests.Setup;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>
/// Task 3.8a: the stay-awake locks (wake lock + Wi-Fi lock) are taken ONCE when "Backup now" starts and let go ONCE, however the
/// backup ends. A forgotten lock would keep the phone awake and drain the battery.
/// </summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class BackupControllerLockTests
{
    // A photo that takes a few seconds to read, so the test can act while the backup runs.
    private static void AddSlowPhoto(Setup s)
    {
        s.H.AddPhoto("slow.jpg", seed: 1, size: 200_000);
        s.H.Folder.SlowReads("slow.jpg", TimeSpan.FromMilliseconds(300));
    }

    private static async Task StartAndWaitUntilRunningAsync(Setup s)
    {
        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(() => s.Controller.Status.Phase == BackupPhase.Running, "the run to start");
        Assert.True(s.Locks.IsHeld); // held while the backup runs
    }

    [Fact]
    public async Task Locks_AreHeldDuringTheBackup_AndReleasedOnce_WhenItCompletes()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        var heldWhileRunning = false;
        s.Controller.Changed += () => heldWhileRunning |= s.Controller.Status.Phase == BackupPhase.Running && s.Locks.IsHeld;

        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);

        Assert.True(heldWhileRunning);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task Locks_AreReleasedOnce_WhenThePersonStopsTheBackup()
    {
        await using var s = await Setup.StartAsync();
        AddSlowPhoto(s);
        await StartAndWaitUntilRunningAsync(s);

        s.Controller.Stop(StopReason.Person);

        Assert.Equal(BackupRunKind.Stopped, (await s.Host.Run!).Kind);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task Locks_AreReleasedOnce_WhenTheEngineThrows()
    {
        await using var s = await Setup.StartAsync(engine: (h, pause) =>
            new BackupEngine(new BrokenPhoneList(), h.Kit.Store, h.Server.StableHttp, pause: pause));

        var result = await s.StartAndWaitAsync();

        Assert.Equal(BackupRunKind.Failed, result.Kind);
        Assert.Contains("The phone's photo list broke.", result.Message, StringComparison.Ordinal);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task Locks_AreReleasedOnce_WhenAndroidsSixHourLimitStopsTheBackup()
    {
        await using var s = await Setup.StartAsync();
        AddSlowPhoto(s);
        await StartAndWaitUntilRunningAsync(s);

        s.Controller.Stop(StopReason.AndroidTimeLimit);

        Assert.Equal(BackupTexts.StoppedByAndroidTimeLimit, (await s.Host.Run!).Message);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task Locks_AreReleasedOnce_WhenThePersonLogsOut()
    {
        await using var s = await Setup.StartAsync();
        AddSlowPhoto(s);
        await StartAndWaitUntilRunningAsync(s);

        await s.Controller.StopAndWaitAsync(StopReason.LoggingOut, CancellationToken.None);

        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task Locks_AreReleasedOnce_WhenAndroidEndsTheService()
    {
        await using var s = await Setup.StartAsync();
        AddSlowPhoto(s);
        await StartAndWaitUntilRunningAsync(s);

        s.Host.EndService();

        Assert.Equal(BackupRunKind.Stopped, (await s.Host.Run!).Kind);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task Locks_AreReleasedOnce_WhenAndroidRefusesToStartTheService()
    {
        await using var s = await Setup.StartAsync();
        s.Host.Refuse = new InvalidOperationException("Android did not allow it.");

        Assert.Null(s.Controller.Start());

        Assert.Equal(BackupPhase.Idle, s.Controller.Status.Phase);
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task Locks_AreReleasedOnce_WhenTheServiceNeverRuns_AndTheScreenSaysSo()
    {
        await using var s = await Setup.StartAsync();
        s.Host.NeverRuns = true;

        Assert.Null(s.Controller.Start());
        s.H.Kit.Time.Advance(BackupController.StartLimit - TimeSpan.FromSeconds(1));
        Assert.Equal(BackupPhase.Starting, s.Controller.Status.Phase); // still waiting for the service
        Assert.True(s.Locks.IsHeld);

        s.H.Kit.Time.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(BackupPhase.Idle, s.Controller.Status.Phase);
        Assert.Equal(BackupTexts.ServiceDidNotStart, s.Controller.Status.LastResult!.Message);
        Assert.Null(s.Controller.WhyNotStart()); // Backup now can be tapped again
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task Locks_AreReleasedOnce_WhenThePersonLoggedOutBeforeTheServiceRan()
    {
        await using var s = await Setup.StartAsync();
        s.Host.NeverRuns = true;
        Assert.Null(s.Controller.Start());
        s.Account.Current = null;

        Assert.Equal(BackupRunKind.LoginEnded, (await s.Controller.RunAsync(CancellationToken.None)).Kind);

        s.Locks.AssertTakenOnceAndReleasedOnce();
        s.H.Kit.Time.Advance(BackupController.StartLimit * 2); // the start's time limit does not end it a second time
        s.Locks.AssertTakenOnceAndReleasedOnce();
    }

    [Fact]
    public async Task TwoBackupsInARow_TakeAndReleaseTheLocksOnceEach()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto("a.jpg", seed: 1);
        await s.StartAndWaitAsync();
        s.Locks.AssertTakenOnceAndReleasedOnce();

        s.H.AddPhoto("b.jpg", seed: 2);
        await s.StartAndWaitAsync();

        Assert.Equal(2, s.Locks.Acquires);
        Assert.Equal(2, s.Locks.Releases);
        Assert.Equal(0, s.Locks.Mistakes);
        Assert.False(s.Locks.IsHeld);
    }

    /// <summary>A phone whose photo list breaks with an error the engine does not expect.</summary>
    private sealed class BrokenPhoneList : IPhoneMedia
    {
        public bool ReadsOriginals => true;

        public async IAsyncEnumerable<PhoneItem> ListAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            throw new InvalidOperationException("The phone's photo list broke.");
#pragma warning disable CS0162 // an iterator needs a yield
            yield break;
#pragma warning restore CS0162
        }

        public Task<Stream> OpenReadAsync(string itemId, long fromOffset, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Not used.");
    }
}
