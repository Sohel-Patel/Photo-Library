using Microsoft.EntityFrameworkCore;

using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Core.Tests;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>Task 3.8a: the engine's additions for the phone: the upload date, the bytes still to send, and a run the phone killed.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class EngineSummaryTests
{
    [Fact]
    public async Task PhotoWithoutItsOwnDate_GetsThePhonesDateTakenOnTheServer()
    {
        await using var h = await EngineHarness.StartAsync();
        var path = Path.Combine(h.Kit.PhoneFolder, "WhatsApp/IMG-1.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, TestFiles.Jpeg()); // no EXIF date, like a picture from WhatsApp
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 3, 3, 3, 3, 3, DateTimeKind.Utc)); // copied to the phone much later
        var taken = new DateTimeOffset(2025, 7, 14, 9, 30, 0, TimeSpan.Zero);
        h.Folder.SetTaken("WhatsApp/IMG-1.jpg", taken.ToUnixTimeMilliseconds());

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        var takenOnServer = await h.Server.Server.WithDatabaseAsync(async (db, _) => (await db.Assets.SingleAsync()).TakenAtUtc);
        Assert.Equal(taken.UtcDateTime, DateTime.SpecifyKind(takenOnServer, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Summary_SaysHowManyBytesAreStillToSend_AndNothingAfterABackup()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("a.jpg", seed: 1, size: 3_000);
        h.AddPhoto("b.jpg", seed: 2, size: 5_000);
        await h.Kit.ScanAsync(); // the phone's list knows them; nothing is sent yet

        var before = await h.Engine.GetSummaryAsync(CancellationToken.None);
        Assert.Equal(2, before.Waiting);
        Assert.Equal(8_000, before.WaitingBytes);

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        var after = await h.Engine.GetSummaryAsync(CancellationToken.None);
        Assert.Equal(0, after.WaitingBytes);
    }

    [Fact]
    public async Task RunThePhoneKilled_IsInterrupted_UntilTheNextRunEnds()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("a.jpg", seed: 1);

        // A run that started and never ended: the app was killed during it.
        await h.Kit.Store.BeginRunAsync(h.Target, CancellationToken.None);
        await h.RestartAppAsync();

        var killed = await h.Engine.GetSummaryAsync(CancellationToken.None);
        Assert.True(killed.LastRunInterrupted);
        Assert.Null(killed.LastRun!.EndedUtc);

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        var after = await h.Engine.GetSummaryAsync(CancellationToken.None);
        Assert.False(after.LastRunInterrupted);
        Assert.Equal(nameof(BackupRunKind.Complete), after.LastRun!.Result);
    }

    [Fact]
    public async Task RunThatIsGoingOn_IsNotCalledInterrupted()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("a.jpg", seed: 1, size: 100_000);
        h.Folder.SlowReads("a.jpg", TimeSpan.FromMilliseconds(30));

        using var stop = new CancellationTokenSource();
        var run = h.Engine.RunAsync(h.Target, h.Progress, stop.Token);
        await EngineHarness.WaitForAsync(() => h.Engine.IsRunning && h.Progress.Reports.Count > 0, "the run to start");

        var during = await h.Engine.GetSummaryAsync(CancellationToken.None);
        Assert.False(during.LastRunInterrupted);
        Assert.Null(during.LastRun!.EndedUtc);

        await stop.CancelAsync();
        Assert.Equal(BackupRunKind.Stopped, (await run).Kind);
        Assert.False(h.Engine.IsRunning);
        Assert.False((await h.Engine.GetSummaryAsync(CancellationToken.None)).LastRunInterrupted); // a Stop is not a kill
    }
}
