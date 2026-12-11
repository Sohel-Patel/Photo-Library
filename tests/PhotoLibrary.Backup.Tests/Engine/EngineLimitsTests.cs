using System.Net;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Fingerprints;
using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Remote;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>What the server will not take: too big, a type it does not know, refused three times, no room.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class EngineLimitsTests
{
    private const long Gb = 1024L * 1024 * 1024;

    // ---------------------------------------------------------------- too big

    [Fact]
    public async Task FileLargerThanTheServerLimit_IsTooBig_NeverReadAndNeverSent_AndDoesNotBlockComplete()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ServerSettings = new Dictionary<string, string?> { ["MaxUploadSizeMb"] = "1" } });
        var big = h.AddPhoto("big.jpg", seed: 1, size: 1_500_000); // more than 1 MB
        var small = h.AddPhoto("small.jpg", seed: 2);

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(BackupItemState.TooBig, (await h.Kit.ItemAsync(big)).State);
        Assert.Equal(0, h.Phone.BytesRead(big));
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(small)).State);
        Assert.Equal(1, (await h.Engine.GetSummaryAsync(default)).TooBig);
        Assert.Equal(1, h.UploadStarts);
    }

    [Fact]
    public async Task TooBigItem_IsAskedAgainEveryRun_AndSentOnceTheServerLimitAllowsIt()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1);
        await h.Kit.ScanAsync();
        await h.Kit.Store.MarkTooBigAsync(id, default); // the server's limit was lower when this was saved

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(id)).State);
    }

    // ---------------------------------------------------------------- not accepted

    [Fact]
    public async Task TypeTheServerDoesNotTake_IsNotAcceptedWithoutUploading_AndIsUploadedOnceTheTypeIsTaken()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("clip.jpg", seed: 1);
        h.Folder.SetMimeType(id, "application/x-strange");

        var first = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, first.Kind);
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.NotAccepted, item.State);
        Assert.Equal(NotAcceptedReason.Type, item.NotAcceptedReason);
        Assert.Equal(0, h.Phone.BytesRead(id)); // not even read
        Assert.Equal(0, h.UploadStarts);
        Assert.Equal(1, (await h.Engine.GetSummaryAsync(default)).NotAcceptedType);

        h.Folder.SetMimeType(id, "image/jpeg"); // the same as "the server learned this type": it is worked out again every run
        var second = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, second.Kind);
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(id)).State);
        Assert.Equal(1, h.UploadStarts);
    }

    [Fact]
    public async Task ItemRefusedThreeTimes_IsNotAccepted_LeftAloneFor24Hours_ThenTriedAgain()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddNotAPhoto("fake.jpg");

        var first = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, first.Kind); // "not accepted" does not block Backup complete
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.NotAccepted, item.State);
        Assert.Equal(NotAcceptedReason.Refused, item.NotAcceptedReason);
        Assert.Equal(3, h.UploadStarts); // three tries
        Assert.False(string.IsNullOrWhiteSpace(item.LastProblem));

        await h.RunAsync(); // right away: left alone
        Assert.Equal(3, h.UploadStarts);

        h.Kit.Time.Advance(TimeSpan.FromHours(25));
        await h.RunAsync(); // another chance: up to 3 more tries
        Assert.Equal(6, h.UploadStarts);
        Assert.Equal(BackupItemState.NotAccepted, (await h.Kit.ItemAsync(id)).State);
    }

    [Fact]
    public async Task TryAgain_PutsRefusedItemsBackAtOnce_WithNoTriesUsed()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddNotAPhoto("fake.jpg");
        await h.RunAsync();

        var putBack = await h.Engine.TryNotAcceptedAgainAsync(null, default);

        Assert.Equal(1, putBack);
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Hashed, item.State);
        Assert.Equal(0, item.Tries);
        await h.RunAsync();
        Assert.Equal(6, h.UploadStarts);
    }

    [Fact]
    public async Task FileThePhoneCannotRead_IsNotUploaded_TheOthersAre_AndTheRunIsNotComplete()
    {
        await using var h = await EngineHarness.StartAsync();
        var broken = h.AddPhoto("broken.jpg", seed: 1);
        var fine = h.AddPhoto("fine.jpg", seed: 2);
        h.Folder.FailReads(broken, afterBytes: 0);

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.NotComplete, result.Kind);
        Assert.Equal(1, result.ItemsNotBackedUp);
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(fine)).State);
        var item = await h.Kit.ItemAsync(broken);
        Assert.Equal(BackupItemState.New, item.State);
        Assert.False(string.IsNullOrWhiteSpace(item.LastProblem));
        Assert.Equal(0, item.Tries);
    }

    // ---------------------------------------------------------------- the phone stops giving files

    // Scan and fingerprint the files first (while the phone still reads them), so that a read failure later happens in the UPLOAD step.
    private static async Task FingerprintAllNowAsync(EngineHarness h)
    {
        await h.Kit.ScanAsync();
        using var fingerprinter = new Fingerprinter(h.Folder, h.Kit.Store);
        await fingerprinter.FingerprintAsync(await h.Kit.Store.ListAsync(BackupItemState.New, false, CancellationToken.None), CancellationToken.None);
    }

    [Fact]
    public async Task OneFileTheUploadCannotRead_CountsThreeTries_AndGoesToNotAccepted_TheRunGoesOn()
    {
        await using var h = await EngineHarness.StartAsync();
        var broken = h.AddPhoto("broken.jpg", seed: 1);
        var fine = h.AddPhoto("fine.jpg", seed: 2);
        await FingerprintAllNowAsync(h);
        h.Folder.FailReads(broken, afterBytes: 0);

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind); // "not accepted" does not block Backup complete
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(fine)).State);
        var item = await h.Kit.ItemAsync(broken);
        Assert.Equal(BackupItemState.NotAccepted, item.State);
        Assert.Equal(NotAcceptedReason.Refused, item.NotAcceptedReason);
        Assert.Equal(3, item.Tries);
    }

    [Fact]
    public async Task SeveralFilesInARowTheUploadCannotRead_EndTheRunAsMediaNotAllowed_AndNoTryIsKept()
    {
        await using var h = await EngineHarness.StartAsync();
        var ids = new[] { h.AddPhoto("a.jpg", seed: 1), h.AddPhoto("b.jpg", seed: 2), h.AddPhoto("c.jpg", seed: 3), h.AddPhoto("d.jpg", seed: 4) };
        await FingerprintAllNowAsync(h);
        foreach (var id in ids)
        {
            h.Folder.FailReads(id, afterBytes: 0); // like the photo permission taken away in the middle of the run
        }

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.MediaNotAllowed, result.Kind);
        Assert.Equal(0, await h.ServerAssetCountAsync());
        foreach (var id in ids)
        {
            var item = await h.Kit.ItemAsync(id);
            Assert.NotEqual(BackupItemState.NotAccepted, item.State);
            Assert.Equal(0, item.Tries);
        }

        // The permission is back: the next run sends everything.
        foreach (var id in ids)
        {
            h.Folder.FailReads(id, afterBytes: null);
        }

        var again = await h.RunAsync();
        Assert.Equal(BackupRunKind.Complete, again.Kind);
        Assert.Equal(4, await h.ServerAssetCountAsync());
    }

    [Fact]
    public async Task SeveralFilesInARowTheFingerprintStepCannotRead_EndTheRunAsMediaNotAllowed()
    {
        await using var h = await EngineHarness.StartAsync();
        var ids = new[] { h.AddPhoto("a.jpg", seed: 1), h.AddPhoto("b.jpg", seed: 2), h.AddPhoto("c.jpg", seed: 3) };
        foreach (var id in ids)
        {
            h.Folder.FailReads(id, afterBytes: 0);
        }

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.MediaNotAllowed, result.Kind);
        Assert.Equal(0, await h.ServerAssetCountAsync());
    }

    [Fact]
    public async Task UnreadableFilesWithAReadableFileBetween_AreNotAStreak_TheRunDoesNotStop()
    {
        await using var h = await EngineHarness.StartAsync();
        // Newest first: a (broken), b (fine), c (broken), d (fine), e (broken). Never 3 broken ones in a row.
        var now = DateTimeOffset.UtcNow;
        var broken = new[]
        {
            h.AddPhoto("a.jpg", seed: 1, modified: now.AddMinutes(-1)),
            h.AddPhoto("c.jpg", seed: 3, modified: now.AddMinutes(-3)),
            h.AddPhoto("e.jpg", seed: 5, modified: now.AddMinutes(-5)),
        };
        h.AddPhoto("b.jpg", seed: 2, modified: now.AddMinutes(-2));
        h.AddPhoto("d.jpg", seed: 4, modified: now.AddMinutes(-4));
        foreach (var id in broken)
        {
            h.Folder.FailReads(id, afterBytes: 0);
        }

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.NotComplete, result.Kind);
        Assert.Equal(2, await h.ServerAssetCountAsync());
    }

    // ---------------------------------------------------------------- room

    private static HarnessSettings DiskWith(long freeBytes, int statusReadEveryFiles = 50) => new()
    {
        ServerSettings = new Dictionary<string, string?> { ["MinFreeSpaceGb"] = "5" },
        ConfigureServices = services => services.Replace(ServiceDescriptor.Singleton<IDiskSpace>(new FakeDiskSpace(freeBytes))),
        StatusReadEveryFiles = statusReadEveryFiles,
    };

    [Fact]
    public async Task RoomTooSmall_SmallerFilesStillGo_ThenTheRunEndsAsServerFull()
    {
        // 250,000 bytes of room. Newest first: 400 KB (does not fit), 100 KB, 100 KB (50 KB left), 100 KB (does not fit now).
        await using var h = await EngineHarness.StartAsync(DiskWith(5 * Gb + 250_000));
        h.AddPhoto("oldest.jpg", seed: 1, size: 100_000);
        h.AddPhoto("second.jpg", seed: 2, size: 100_000);
        h.AddPhoto("third.jpg", seed: 3, size: 100_000);
        h.AddPhoto("newest-big.jpg", seed: 4, size: 400_000);

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.ServerFull, result.Kind);
        Assert.Equal(2, result.ItemsUploaded);
        Assert.Equal(2, result.ItemsNotBackedUp);
        Assert.Contains("does not fit", result.Reason);
        Assert.Equal(BackupItemState.Hashed, (await h.Kit.ItemAsync("newest-big.jpg")).State); // fingerprinted and checked, counts are true
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync("third.jpg")).State);
    }

    [Fact]
    public async Task ServerTakesNoUploads_NothingIsSent_TheRunStillFingerprintsAndChecks_AndEndsWithTheServersWords()
    {
        await using var h = await EngineHarness.StartAsync(DiskWith(5 * Gb - 1_000_000)); // below the 5 GB that must stay free
        var id = h.AddPhoto("a.jpg", seed: 1);
        var status = await new BackupServerClient(h.Server.StableHttp).GetStatusAsync(default);
        Assert.False(status.Value!.UploadsAccepted);

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.ServerFull, result.Kind);
        Assert.Equal(status.Value.Reason, result.Reason); // the server's own words
        Assert.Equal(0, h.UploadStarts);
        Assert.Equal(BackupItemState.Hashed, (await h.Kit.ItemAsync(id)).State);
    }

    [Fact]
    public async Task ServerAnswers507ForOneFile_ThatFileWaits_SmallerFilesGoOn_AndTheServersWordsAreShown()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("older.jpg", seed: 1);
        h.AddPhoto("newer.jpg", seed: 2);
        h.Faults.AnswerNextStart(HttpStatusCode.InsufficientStorage, "The server has no room for this file.");

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.ServerFull, result.Kind);
        Assert.Equal("The server has no room for this file.", result.Reason);
        Assert.Equal(1, result.ItemsUploaded);
        Assert.Equal(BackupItemState.Hashed, (await h.Kit.ItemAsync("newer.jpg")).State); // got the 507
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync("older.jpg")).State);
        Assert.Equal(0, (await h.Kit.ItemAsync("newer.jpg")).Tries); // no room is not the photo's fault
    }

    [Fact]
    public async Task ServerStatus_IsReadAgainAfterEveryFewFiles()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { StatusReadEveryFiles = 2 });
        for (var i = 1; i <= 5; i++)
        {
            h.AddPhoto($"p{i}.jpg", seed: i);
        }

        await h.RunAsync();

        Assert.Equal(3, h.StatusReads); // at the start, after 2 files, after 4 files
    }

    private sealed class FakeDiskSpace(long freeBytes) : IDiskSpace
    {
        public long GetFreeBytes(string path) => freeBytes;
    }
}
