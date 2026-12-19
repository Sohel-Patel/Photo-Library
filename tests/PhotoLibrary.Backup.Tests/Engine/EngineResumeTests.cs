using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Remote;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>A big photo (100 KB, pieces of 20 KB) is cut off in every way we can think of: the next run goes on from the offset, never from 0.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class EngineResumeTests
{
    private const int Size = 100_000;

    // Stops (the person pressed Stop) while the third piece is on its way.
    private static CancellationTokenSource StopDuringThirdPiece(EngineHarness h)
    {
        var stop = new CancellationTokenSource();
        h.Faults.AfterWrite = _ =>
        {
            if (h.PatchCount >= 3)
            {
                stop.Cancel();
            }
        };
        return stop;
    }

    [Fact]
    public async Task StopMidUpload_TheListIsCorrect_AndTheNextRunGoesOnFromTheOffsetNotFromZero()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        using var stop = StopDuringThirdPiece(h);

        var first = await h.RunAsync(stop.Token);

        Assert.Equal(BackupRunKind.Stopped, first.Kind);
        var half = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Uploading, half.State);
        Assert.NotNull(half.UploadPath);
        Assert.Equal(0, half.Tries); // a stop is not a failure
        Assert.True(half.LastOffset is >= 20_000 and <= 40_000 && half.LastOffset % 20_000 == 0, $"LastOffset was {half.LastOffset}");

        h.Faults.AfterWrite = null;
        h.Phone.Reset();
        var patchesBefore = h.PatchCount;
        var second = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, second.Kind);
        Assert.Equal(1, h.UploadStarts); // the same upload was continued
        var firstPatchOfSecondRun = h.Faults.Seen.Where(r => r.Method == "PATCH").Skip(patchesBefore).First();
        Assert.True(firstPatchOfSecondRun.UploadOffset >= 20_000, $"The second run started at {firstPatchOfSecondRun.UploadOffset}");
        Assert.True(h.Phone.BytesRead(id) < Size, "The file must not be read from the start again.");
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task ResumedUpload_NoProgressReportEverShowsZero_TheFirstOneAlreadyStartsAtTheSavedOffset()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        using var stop = StopDuringThirdPiece(h);
        await h.RunAsync(stop.Token);
        var saved = (await h.Kit.ItemAsync(id)).LastOffset;
        Assert.True(saved >= 20_000, $"LastOffset was {saved}");

        h.Faults.AfterWrite = null;
        h.Phone.Reset();
        var reportsBefore = h.Progress.Reports.Count;
        var second = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, second.Kind);
        var uploading = h.Progress.Reports.Skip(reportsBefore).Where(r => r.Stage == BackupStage.Uploading).ToList();
        Assert.NotEmpty(uploading);
        Assert.True(uploading[0].BytesDone >= saved, $"The first report of the resumed upload said {uploading[0].BytesDone}, the saved offset is {saved}");
        Assert.All(uploading, r => Assert.True(r.BytesDone >= saved, $"A report said {r.BytesDone}, the saved offset is {saved}"));
    }

    [Fact]
    public async Task AppRestart_NewEngineOnTheSameList_GoesOnFromTheOffset()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        using var stop = StopDuringThirdPiece(h);
        await h.RunAsync(stop.Token);
        h.Faults.AfterWrite = null;

        await h.RestartAppAsync(); // the app was closed: only the list file is left
        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, h.UploadStarts);
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(id)).State);
    }

    [Fact]
    public async Task ServerRestartsMidUpload_TheRunWaitsAndGoesOn_WithoutASecondStart()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ServerWaitLimit = TimeSpan.FromDays(30) });
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        h.Faults.StallPatch(3, 200); // the third piece freezes
        var run = h.RunAsync();
        var finished = h.MoveClockWhileWaitingAsync(run);

        await h.Faults.StallStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await h.Server.RestartAsync(); // the server process stops and starts again on the same folder
        var result = await finished.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, h.UploadStarts);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task ConnectionCutMidPiece_TheRunGoesOnFromTheOffsetTheServerHas_NoTryIsCounted()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        h.Faults.CutPatch(2, 5_000);

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, h.UploadStarts);
        Assert.Null((await h.Kit.ItemAsync(id)).LastProblem);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task AnswerOfTheLastPieceIsLost_TheServerSavedTheFile_ItIsConfirmedAndNotSentAgain()
    {
        // A timed-out last piece: the server may have been saving the file. It is NOT a failure and NOT a try: ask the check first.
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        h.Faults.LoseAnswerOfPatch(5); // 100,000 / 20,000 = 5 pieces

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(5, h.PatchCount); // nothing was sent twice
        Assert.Equal(1, h.UploadStarts);
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.True(item.SentByThisPhone);
        Assert.Equal(0, item.Tries);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task AnswerOfAMiddlePieceIsLost_TheRunAsksHead_AndSendsOnlyTheRest()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("a.jpg", seed: 1, size: Size);
        h.Faults.LoseAnswerOfPatch(3); // the server has 60,000 bytes, the phone thinks 40,000

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(5, h.PatchCount);
        var offsets = h.Faults.Seen.Where(r => r.Method == "PATCH").Select(r => r.UploadOffset).ToList();
        Assert.Equal([0L, 20_000L, 40_000L, 60_000L, 80_000L], offsets);
    }

    [Fact]
    public async Task HalfUploadExpiredOnTheServer_ANewUploadIsStarted_AndItIsNotATry()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        using var stop = StopDuringThirdPiece(h);
        await h.RunAsync(stop.Token);
        h.Faults.AfterWrite = null;
        var half = await h.Kit.ItemAsync(id);
        var tus = new TusClient(h.Server.StableHttp);
        Assert.True((await tus.DeleteAsync(half.UploadPath!, default)).Ok); // the server cleaned it up

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(2, h.UploadStarts);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
        Assert.Equal(0, (await h.Kit.ItemAsync(id)).Tries);
    }


    // ---------------------------------------------------------------- 423 Locked (gate 4.3)
    // The Wi-Fi goes off and on in the middle of a piece. The server has not noticed the cut yet and still holds the upload for the old request,
    // so the first HEAD after the Wi-Fi is back is answered 423. The app used to count that as a failed try, delete the half upload and start the
    // whole file again from byte 0 (found on the Oppo with an 85 MB file, check 3.8 Part D).

    [Fact]
    public async Task ServerStillHoldsTheUpload_HeadAnswers423_TheRunWaitsAndGoesOnFromTheOffset_NoSecondStartAndNoTry()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        using var stop = StopDuringThirdPiece(h);
        await h.RunAsync(stop.Token);
        h.Faults.AfterWrite = null;
        var saved = (await h.Kit.ItemAsync(id)).LastOffset;
        Assert.True(saved >= 20_000, $"LastOffset was {saved}");
        h.Faults.LockUploadFor(4); // four asks in a row: 423

        var result = await h.MoveClockWhileWaitingAsync(h.RunAsync(), TimeSpan.FromSeconds(3));

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, h.UploadStarts);                      // the same upload was continued, never started over
        Assert.Equal(0, (await h.Kit.ItemAsync(id)).Tries);   // waiting is not a try
        Assert.DoesNotContain(h.Faults.Seen, r => r.Method == "DELETE"); // and the half upload was not thrown away
        var sentFrom = h.Faults.Seen.Where(r => r.Method == "PATCH").Select(r => r.UploadOffset).ToList();
        Assert.DoesNotContain(0L, sentFrom.Skip(1));          // after the first piece of the first run no piece began at 0 again
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task ServerAnswers423ToAPiece_TheRunWaitsAndGoesOnFromTheOffset_NoSecondStartAndNoTry()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        var locked = 0;
        h.Faults.AfterWrite = _ =>
        {
            if (h.PatchCount >= 2 && Interlocked.Exchange(ref locked, 1) == 0)
            {
                h.Faults.LockUploadFor(3); // the answers after this piece: 423 for the next three calls
            }
        };

        var result = await h.MoveClockWhileWaitingAsync(h.RunAsync(), TimeSpan.FromSeconds(3));

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, h.UploadStarts);
        Assert.Equal(0, (await h.Kit.ItemAsync(id)).Tries);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task UploadStaysLockedForever_AfterTheLimitOneTryIsCounted_TheRunDoesNotHangOrSpin()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        h.Faults.LockUploadFor(1_000_000);

        var result = await h.MoveClockWhileWaitingAsync(h.RunAsync(), TimeSpan.FromSeconds(30), giveUpAfterSeconds: 120);

        Assert.Equal(BackupRunKind.Complete, result.Kind); // the run ends (a file that could not be backed up is told in the summary, not as a failed run)
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(3, item.Tries);                                // every 5 minutes of 423 is ONE try, and three tries end it...
        Assert.Equal(BackupItemState.NotAccepted, item.State);      // ...as "not accepted" (another chance later), not an endless loop
    }
    [Fact]
    public async Task UploadFinishedWhileTheAppWasClosed_IsConfirmedWithoutSendingAnything()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: Size);
        using var stop = StopDuringThirdPiece(h);
        await h.RunAsync(stop.Token);
        h.Faults.AfterWrite = null;

        // Meanwhile the rest was sent (the app died after the last byte and before it noticed the answer).
        var half = await h.Kit.ItemAsync(id);
        var tus = new TusClient(h.Server.StableHttp);
        var head = await tus.GetOffsetAsync(half.UploadPath!, default);
        var bytes = h.BytesOf(id);
        Assert.True((await tus.SendAsync(half.UploadPath!, head.Value!.Offset, bytes.Length, Photos.OpenFrom(bytes), null, default)).AllSent);
        var patchesBefore = h.PatchCount;

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(patchesBefore, h.PatchCount);
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.True(item.SentByThisPhone);
    }

    [Fact]
    public async Task AllBytesAreThereButNotTheFile_TheRunLooksAgainForAboutAMinute_ThenCountsOneTry()
    {
        // The server says "I have every byte" but its list does not have the file: it may still be saving it. Not a try before a minute has passed.
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ConfirmWindow = TimeSpan.FromSeconds(60) });
        var id = h.AddPhoto("a.jpg", seed: 1, size: 3_000);
        h.Faults.PretendHeadOffset = 3_000;
        using var stop = new CancellationTokenSource();
        var started = h.Kit.Time.GetUtcNow();
        var run = h.RunAsync(stop.Token);
        var finished = h.MoveClockWhileWaitingAsync(run);

        var tries = 0;
        var waitedUntil = DateTimeOffset.UtcNow.AddSeconds(30);
        while (tries == 0 && DateTimeOffset.UtcNow < waitedUntil)
        {
            await Task.Delay(10);
            tries = (await h.Kit.Store.GetAsync(id, default))?.Tries ?? 0;
        }

        var waitedFor = h.Kit.Time.GetUtcNow() - started;
        await stop.CancelAsync();
        var result = await finished;

        Assert.Equal(1, tries);
        Assert.True(waitedFor >= TimeSpan.FromSeconds(60), $"The first try was counted after only {waitedFor.TotalSeconds} seconds.");
        Assert.True(h.Checks >= 3, $"The check was asked {h.Checks} times."); // it looked again, not once
        Assert.Equal(BackupRunKind.Stopped, result.Kind);
    }
}
