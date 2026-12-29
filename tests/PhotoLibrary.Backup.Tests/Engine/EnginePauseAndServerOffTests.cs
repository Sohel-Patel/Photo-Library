using System.Net;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Remote;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>Pause (no request, no try, goes on from the offset), Stop (always wins), a server that is off, another server at the address, a login that ended.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class EnginePauseAndServerOffTests
{
    private const int Size = 100_000;

    // Pauses (once) while the second piece is on its way.
    private static void PauseDuringSecondPiece(EngineHarness h, string reason)
    {
        var paused = 0;
        h.Faults.AfterWrite = _ =>
        {
            if (h.PatchCount >= 2 && Interlocked.Exchange(ref paused, 1) == 0)
            {
                h.Pause.Pause(reason);
            }
        };
    }

    // ---------------------------------------------------------------- pause

    [Fact]
    public async Task Pause_MidUpload_SendsNoRequest_CountsNoTry_AndResumeGoesOnFromTheOffset()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        PauseDuringSecondPiece(h, "Wi-Fi lost");
        var run = h.RunAsync();

        await EngineHarness.WaitForAsync(() => h.Progress.Has(BackupStage.Paused), "the Paused stage");
        var requestsWhenPaused = h.Faults.Seen.Count;
        await Task.Delay(300);

        Assert.Equal(requestsWhenPaused, h.Faults.Seen.Count); // not a single request while paused
        Assert.Contains(h.Progress.Reports, r => r.Stage == BackupStage.Paused && r.Reason == "Wi-Fi lost");
        var whilePaused = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Uploading, whilePaused.State);
        Assert.Equal(0, whilePaused.Tries);

        h.Faults.AfterWrite = null;
        h.Pause.Resume();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, h.UploadStarts);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task PausedLongerThanTheLimit_TheRunEndsCleanlyAsPaused_AndTheNextRunGoesOn()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { PauseWaitLimit = TimeSpan.FromMinutes(10) });
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        PauseDuringSecondPiece(h, "Battery is low");

        var result = await h.MoveClockWhileWaitingAsync(h.RunAsync());

        Assert.Equal(BackupRunKind.Paused, result.Kind);
        Assert.Equal("Battery is low", result.Reason);
        var half = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Uploading, half.State);
        Assert.Equal(0, half.Tries);

        h.Faults.AfterWrite = null;
        h.Pause.Resume();
        var second = await h.RunAsync();
        Assert.Equal(BackupRunKind.Complete, second.Kind);
        Assert.Equal(1, h.UploadStarts);
    }

    [Fact]
    public async Task PauseLimitOfZero_TheRunEndsAtOnce_BeforeAnyRequest()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { PauseWaitLimit = TimeSpan.Zero });
        h.AddPhoto("a.jpg", seed: 1);
        h.Pause.Pause("Mobile data");

        var requestsBefore = h.Faults.Seen.Count;

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Paused, result.Kind);
        Assert.Equal(requestsBefore, h.Faults.Seen.Count); // not a single request
    }

    [Fact]
    public async Task Stop_WinsOverPause()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Pause.Pause("Mobile data");
        using var stop = new CancellationTokenSource();
        var run = h.RunAsync(stop.Token);
        await EngineHarness.WaitForAsync(() => h.Progress.Has(BackupStage.Paused), "the Paused stage");

        await stop.CancelAsync();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(BackupRunKind.Stopped, result.Kind);
    }

    [Fact]
    public async Task SecondRunAtTheSameTime_AnswersAlreadyRunning()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Pause.Pause("hold on"); // the first run waits at its first request
        using var stop = new CancellationTokenSource();
        var first = h.RunAsync(stop.Token);
        await EngineHarness.WaitForAsync(() => h.Progress.Has(BackupStage.Paused), "the Paused stage");

        var second = await h.RunAsync();

        Assert.Equal(BackupRunKind.AlreadyRunning, second.Kind);
        await stop.CancelAsync();
        Assert.Equal(BackupRunKind.Stopped, (await first).Kind);
        Assert.Equal("Stopped", (await h.Engine.GetSummaryAsync(default)).LastRun!.Result);
    }

    // ---------------------------------------------------------------- server off

    [Fact]
    public async Task ServerOffAtTheStart_NothingIsChanged_AndTheRunEndsAsServerOffAfter30Minutes()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("a.jpg", seed: 1);
        h.Faults.ServerDown = true;

        var started = h.Kit.Time.GetUtcNow();
        var result = await h.MoveClockWhileWaitingAsync(h.RunAsync());

        Assert.Equal(BackupRunKind.ServerOff, result.Kind);
        Assert.True(h.Kit.Time.GetUtcNow() - started >= TimeSpan.FromMinutes(30));
        Assert.Empty(await h.Kit.Store.ListAsync(null, includeGone: true, default)); // the phone was not even read
        Assert.Equal("ServerOff", (await h.Kit.Store.ListRunsAsync(1, default))[0].Result);
    }

    [Fact]
    public async Task ServerOffAtTheStart_ThenBack_TheRunGoesOnAndFinishes()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ServerWaitLimit = TimeSpan.FromDays(30) });
        var id = h.AddPhoto("a.jpg", seed: 1);
        h.Faults.ServerDown = true;
        var run = h.RunAsync();
        var finished = h.MoveClockWhileWaitingAsync(run);
        await EngineHarness.WaitForAsync(() => h.Progress.Has(BackupStage.WaitingForServer), "the WaitingForServer stage");
        await Task.Delay(100); // a few asks fail

        h.Faults.ServerDown = false;
        var result = await finished;

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task ServerOffMidUpload_TheOffsetIsKept_NoTryIsCounted_AndTheNextRunResumes()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        h.Faults.AfterWrite = _ =>
        {
            if (h.PatchCount >= 3)
            {
                h.Faults.ServerDown = true; // the third piece arrives; the fourth finds no server
            }
        };

        var first = await h.MoveClockWhileWaitingAsync(h.RunAsync());

        Assert.Equal(BackupRunKind.ServerOff, first.Kind);
        var half = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Uploading, half.State);
        Assert.Equal(0, half.Tries);
        Assert.True(half.LastOffset >= 40_000, $"LastOffset was {half.LastOffset}");

        h.Faults.AfterWrite = null;
        h.Faults.ServerDown = false;
        var second = await h.RunAsync();
        Assert.Equal(BackupRunKind.Complete, second.Kind);
        Assert.Equal(1, h.UploadStarts); // no second start for the same file
    }

    // ---------------------------------------------------------------- another server, a login that ended, no original files

    [Fact]
    public async Task AnotherServerIdAtTheAddress_TheRunEndsAsDifferentServer_NothingIsChangedOrSent()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("a.jpg", seed: 1);
        h.Target = h.Target with { ServerId = Guid.NewGuid().ToString() };

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.DifferentServer, result.Kind);
        Assert.Equal(0, h.UploadStarts);
        Assert.Null(await h.Kit.Store.GetTargetAsync(default)); // the list does not belong to the stranger either
        Assert.Empty(await h.Kit.Store.ListAsync(null, includeGone: true, default));
    }

    [Fact]
    public async Task ServerComesBackAsADifferentServer_TheRunEndsAsDifferentServer()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ServerWaitLimit = TimeSpan.FromDays(30) });
        h.AddPhoto("a.jpg", seed: 1);
        h.Faults.ServerDown = true;
        var finished = h.MoveClockWhileWaitingAsync(h.RunAsync());
        await EngineHarness.WaitForAsync(() => h.Progress.Has(BackupStage.WaitingForServer), "the WaitingForServer stage");

        h.Faults.PretendedServerId = Guid.NewGuid(); // another computer took over the address
        h.Faults.ServerDown = false;
        var result = await finished;

        Assert.Equal(BackupRunKind.DifferentServer, result.Kind);
        Assert.Equal(0, h.UploadStarts);
    }

    [Fact]
    public async Task LoginThatCannotBeRenewed_TheRunEndsAsLoginEnded()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("a.jpg", seed: 1);
        var engine = h.NewEngine(h.Kit.Store, h.Server.NewClient(accessToken: null)); // no token: every call but server/info answers 401

        var result = await engine.RunAsync(h.Target, BackupChoice.Everything, null, default);

        Assert.Equal(BackupRunKind.LoginEnded, result.Kind);
        Assert.Equal(0, h.UploadStarts);
    }

    [Fact]
    public async Task PhoneThatDoesNotGiveTheOriginals_TheRunEndsAsMediaNotAllowed_AndNothingHappens()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("a.jpg", seed: 1);
        h.Folder.ReadsOriginals = false;

        var requestsBefore = h.Faults.Seen.Count;

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.MediaNotAllowed, result.Kind);
        Assert.Equal(requestsBefore, h.Faults.Seen.Count); // not a single request
        Assert.Empty(await h.Kit.Store.ListAsync(null, includeGone: true, default));
    }

    [Fact]
    public async Task ServerThatAnswersInfoButKeepsAnswering500_TheRunEndsAsServerOff_AndDoesNotLoopForEver()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1);
        h.Faults.OnRequest = (method, path) =>
        {
            if (method == "POST" && path.TrimEnd('/').EndsWith("/uploads", StringComparison.Ordinal))
            {
                h.Faults.AnswerNextStart(HttpStatusCode.InternalServerError, "broken"); // every upload start fails; server/info still works
            }
        };

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.ServerOff, result.Kind);
        Assert.Equal(0, (await h.Kit.ItemAsync(id)).Tries); // a broken server is not the photo's fault
    }
}
