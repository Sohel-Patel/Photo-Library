using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Remote;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>The phone changes under the engine's feet: items still being written, a file that changes during its upload. Also the summary, the record of runs and the progress.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class EnginePhoneChangesTests
{
    [Fact]
    public async Task PendingItem_IsSkipped_DoesNotBlockComplete_AndIsTakenOnceItIsFinished()
    {
        await using var h = await EngineHarness.StartAsync();
        var recording = h.AddPhoto("recording.jpg", seed: 1);
        var done = h.AddPhoto("done.jpg", seed: 2);
        h.Folder.SetPending(recording, true); // the camera is still writing it

        var first = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, first.Kind);
        Assert.Contains("still being written", first.Message);
        Assert.Null(await h.Kit.Store.GetAsync(recording, default)); // no row, no fingerprint, no upload
        Assert.Equal(0, h.Phone.BytesRead(recording));
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(done)).State);
        Assert.Equal(1, (await h.Engine.GetSummaryAsync(default)).SkippedStillWriting);

        h.Folder.SetPending(recording, false);
        var second = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, second.Kind);
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(recording)).State);
        Assert.Equal(0, (await h.Engine.GetSummaryAsync(default)).SkippedStillWriting);
    }

    [Fact]
    public async Task FileChangesWhileItIsSent_ItIsFingerprintedAgain_NoTryIsCounted_AndTheNewBytesArrive()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: 3_000);
        var newBytes = Photos.Make(2, 3_000); // the same size, other bytes: the server's hash will not match the old fingerprint
        h.Faults.OnRequest = (method, path) =>
        {
            if (method == "POST" && path.TrimEnd('/').EndsWith("/uploads", StringComparison.Ordinal))
            {
                h.Faults.OnRequest = null;
                h.Folder.ChangeFile(id, newBytes); // an edit after the fingerprint was made and before the bytes are read
            }
        };

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(2, h.UploadStarts); // the first upload was refused (hash), the second is the new file
        Assert.True(await h.ServerHasAsync(newBytes));
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.Equal(0, item.Tries); // a changed file is not the server's refusal
        Assert.Equal(Photos.Hash(newBytes), item.Sha256);
    }

    [Fact]
    public async Task Summary_CountsEverythingTheScreenShows()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ServerSettings = new Dictionary<string, string?> { ["MaxUploadSizeMb"] = "1" } });
        h.AddPhoto("ok1.jpg", seed: 1);
        h.AddPhoto("ok2.jpg", seed: 2);
        h.AddPhoto("big.jpg", seed: 3, size: 1_500_000);
        var strange = h.AddPhoto("strange.jpg", seed: 4);
        h.Folder.SetMimeType(strange, "application/x-strange");
        var recording = h.AddPhoto("recording.jpg", seed: 5);
        h.Folder.SetPending(recording, true);
        var deleted = h.AddPhoto("deleted.jpg", seed: 6);
        await h.AddDeletedForeverOnServerAsync(Photos.Hash(h.BytesOf(deleted)));

        var result = await h.RunAsync();
        var summary = await h.Engine.GetSummaryAsync(default);

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(2, summary.BackedUp);
        Assert.Equal(0, summary.Waiting);
        Assert.Equal(1, summary.TooBig);
        Assert.Equal(1, summary.NotAcceptedType);
        Assert.Equal(0, summary.NotAcceptedRefused);
        Assert.Equal(1, summary.DeletedOnServer);
        Assert.Equal(1, summary.SkippedStillWriting);
        Assert.Equal("Complete", summary.LastRun!.Result);
        Assert.Equal(2, summary.LastRun.ItemsUploaded);
    }

    [Fact]
    public async Task Runs_AreRecorded_AndARunThatNeverEndedIsClosedAsInterrupted()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("a.jpg", seed: 1);
        await h.Kit.Store.BeginRunAsync(h.Target, default); // the app was killed in the middle of this one

        await h.RunAsync();
        var runs = await h.Kit.Store.ListRunsAsync(5, default);

        Assert.Equal(2, runs.Count);
        Assert.Equal("Complete", runs[0].Result);
        Assert.Equal(1, runs[0].ItemsUploaded);
        Assert.Equal(1, runs[0].ItemsConfirmed);
        Assert.True(runs[0].BytesSent > 0);
        Assert.NotNull(runs[0].EndedUtc);
        Assert.Equal("Interrupted", runs[1].Result);
    }

    [Fact]
    public async Task Progress_ShowsTheStagesOfARun_AndTheFileBeingSent()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("holiday.jpg", seed: 1, size: 50_000);

        await h.RunAsync();

        var stages = h.Progress.Reports.Select(r => r.Stage).ToHashSet();
        Assert.Contains(BackupStage.Scanning, stages);
        Assert.Contains(BackupStage.Fingerprinting, stages);
        Assert.Contains(BackupStage.Checking, stages);
        Assert.Contains(BackupStage.Uploading, stages);
        Assert.Contains(BackupStage.Confirming, stages);
        var sending = h.Progress.Reports.Where(r => r.Stage == BackupStage.Uploading && r.BytesDone > 0).ToList();
        Assert.NotEmpty(sending);
        Assert.All(sending, r => Assert.Equal("holiday.jpg", r.FileName));
        Assert.All(sending, r => Assert.Equal(50_000, r.BytesTotal));
        Assert.Equal(50_000, h.Progress.Reports.Max(r => r.RunBytesSent));
    }
}
