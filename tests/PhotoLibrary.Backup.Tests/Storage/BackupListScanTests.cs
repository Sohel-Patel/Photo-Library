using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests.Storage;

public class BackupListScanTests
{
    [Fact]
    public async Task NewPhoneItems_GetARowInStateNew()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        kit.AddFile("b.mp4", 200);

        var scan = await kit.ScanAsync();

        Assert.Equal(2, scan.NewItems);
        var a = await kit.ItemAsync("a.jpg");
        Assert.Equal(BackupItemState.New, a.State);
        Assert.Equal("image/jpeg", a.MimeType);
        Assert.Equal(100, a.SizeBytes);
        Assert.Null(a.Sha256);
        Assert.Equal(kit.Time.GetUtcNow(), a.FirstSeenUtc);
        Assert.False(a.IsGone);
    }

    [Fact]
    public async Task ScanningTwice_ChangesNothingTheSecondTime()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        kit.AddFile("b.jpg");
        await kit.ScanAsync();
        await kit.HashAllAsync();

        var second = await kit.ScanAsync();

        Assert.Equal(0, second.NewItems + second.ChangedItems + second.GoneItems + second.RenamedItems);
        Assert.Equal(2, second.UnchangedItems);
        Assert.All(await kit.Store.ListAsync(null, false, CancellationToken.None), i => Assert.Equal(BackupItemState.Hashed, i.State));
    }

    [Theory]
    [InlineData("size")]
    [InlineData("modified")]
    [InlineData("generation")]
    public async Task ChangedItem_GoesBackToNew_AndItsFingerprintIsDropped(string what)
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        Assert.Equal(BackupItemState.Hashed, (await kit.ItemAsync("a.jpg")).State);

        switch (what)
        {
            case "size":
                kit.Media.ChangeFile("a.jpg", new byte[150]);
                break;
            case "modified":
                kit.Media.SetModified("a.jpg", 1_000);
                break;
            default:
                kit.Media.SetGeneration("a.jpg", 5);
                break;
        }

        var scan = await kit.ScanAsync();

        Assert.Equal(1, scan.ChangedItems);
        var a = await kit.ItemAsync("a.jpg");
        Assert.Equal(BackupItemState.New, a.State);
        Assert.Null(a.Sha256);
        Assert.False(a.HasValidFingerprint);
    }

    [Fact]
    public async Task ChangedItem_ForgetsEverythingAboutItsOldBackup()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        await kit.Store.MarkConfirmedAsync("a.jpg", sentByThisPhone: true, CancellationToken.None);
        await kit.Store.NoteProblemAsync("a.jpg", "old trouble", CancellationToken.None);

        kit.Media.ChangeFile("a.jpg", new byte[150]);
        await kit.ScanAsync();

        var a = await kit.ItemAsync("a.jpg");
        Assert.Equal(BackupItemState.New, a.State);
        Assert.Null(a.ConfirmedUtc);
        Assert.False(a.SentByThisPhone);
        Assert.Null(a.LastProblem);
        Assert.Equal(0, a.Tries);
    }

    [Fact]
    public async Task HalfUploadOfAChangedFile_IsGivenBackToTheCaller()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        await kit.Store.MarkUploadingAsync("a.jpg", "/api/v1/uploads/abc", 40, CancellationToken.None);

        kit.Media.ChangeFile("a.jpg", new byte[150]);
        var scan = await kit.ScanAsync();

        Assert.Equal([new AbandonedUpload("a.jpg", "/api/v1/uploads/abc")], scan.AbandonedUploads);
        var a = await kit.ItemAsync("a.jpg");
        Assert.Null(a.UploadPath);
        Assert.Equal(0, a.LastOffset);
    }

    [Fact]
    public async Task NewNameOnly_KeepsTheStateAndTheFingerprint()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        var before = await kit.ItemAsync("a.jpg");

        kit.Media.SetFileName("a.jpg", "Beach.jpg");
        var scan = await kit.ScanAsync();

        Assert.Equal(1, scan.RenamedItems);
        var after = await kit.ItemAsync("a.jpg");
        Assert.Equal("Beach.jpg", after.FileName);
        Assert.Equal(BackupItemState.Hashed, after.State);
        Assert.Equal(before.Sha256, after.Sha256);
    }

    [Fact]
    public async Task ItemRemovedFromThePhone_StaysAsHistory_AndNoLongerCounts()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        kit.AddFile("b.jpg");
        await kit.ScanAsync();
        await kit.HashAllAsync();
        await kit.Store.MarkConfirmedAsync("a.jpg", true, CancellationToken.None);

        kit.Time.Advance(TimeSpan.FromHours(2));
        kit.Media.RemoveFile("a.jpg");
        var scan = await kit.ScanAsync();

        Assert.Equal(1, scan.GoneItems);
        var a = await kit.ItemAsync("a.jpg");
        Assert.True(a.IsGone);
        Assert.Equal(kit.Time.GetUtcNow(), a.GoneFromPhoneUtc);
        Assert.Equal(BackupItemState.Confirmed, a.State); // "backed up on <date>" is kept
        Assert.NotNull(a.ConfirmedUtc);

        var counts = await kit.Store.CountByStateAsync(CancellationToken.None);
        Assert.Equal(0, counts[BackupItemState.Confirmed]);
        Assert.Equal(1, counts[BackupItemState.Hashed]);
        Assert.Equal(["b.jpg"], (await kit.Store.ListAsync(null, includeGone: false, CancellationToken.None)).Select(i => i.ItemId));
        Assert.Equal(2, (await kit.Store.ListAsync(null, includeGone: true, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task RemovedItemWithAnUploadInProgress_DropsTheUpload_AndKeepsItsFingerprint()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        await kit.ScanAsync();
        await kit.HashAllAsync();
        await kit.Store.MarkUploadingAsync("a.jpg", "/api/v1/uploads/abc", 10, CancellationToken.None);

        kit.Media.RemoveFile("a.jpg");
        var scan = await kit.ScanAsync();

        Assert.Equal([new AbandonedUpload("a.jpg", "/api/v1/uploads/abc")], scan.AbandonedUploads);
        var a = await kit.ItemAsync("a.jpg");
        Assert.Equal(BackupItemState.Hashed, a.State);
        Assert.Null(a.UploadPath);
        Assert.NotNull(a.Sha256);
    }

    [Fact]
    public async Task ItemThatComesBackUnchanged_IsNotGoneAnyMore_AndKeepsItsFingerprint()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        await kit.ScanAsync();
        await kit.HashAllAsync();
        var sha = (await kit.ItemAsync("a.jpg")).Sha256;
        var full = Path.Combine(kit.PhoneFolder, "a.jpg");
        var bytes = File.ReadAllBytes(full);
        var modified = File.GetLastWriteTimeUtc(full);

        kit.Media.RemoveFile("a.jpg");
        await kit.ScanAsync();
        Assert.True((await kit.ItemAsync("a.jpg")).IsGone);

        File.WriteAllBytes(full, bytes);
        File.SetLastWriteTimeUtc(full, modified);
        var scan = await kit.ScanAsync();

        Assert.Equal(1, scan.ReturnedItems);
        var a = await kit.ItemAsync("a.jpg");
        Assert.False(a.IsGone);
        Assert.Equal(BackupItemState.Hashed, a.State);
        Assert.Equal(sha, a.Sha256);
    }

    [Fact]
    public async Task PendingItem_GetsNoRow_AndIsCountedAsSkipped()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("done.jpg");
        kit.AddFile("recording.mp4");
        kit.Media.SetPending("recording.mp4", true);

        var scan = await kit.ScanAsync();

        Assert.Equal(1, scan.NewItems);
        Assert.Equal(1, scan.PendingSkipped);
        Assert.Equal(["recording.mp4"], scan.PendingItemIds);
        Assert.Null(await kit.Store.GetAsync("recording.mp4", CancellationToken.None));
    }

    [Fact]
    public async Task PendingItem_IsTakenInTheNextScan_WhenItIsFinished()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("recording.mp4");
        kit.Media.SetPending("recording.mp4", true);
        await kit.ScanAsync();

        kit.Media.SetPending("recording.mp4", false);
        var scan = await kit.ScanAsync();

        Assert.Equal(1, scan.NewItems);
        Assert.Equal(0, scan.PendingSkipped);
        Assert.Equal(BackupItemState.New, (await kit.ItemAsync("recording.mp4")).State);
    }

    [Fact]
    public async Task ExistingItemThatIsPendingNow_IsLeftAsItIs_NotChangedAndNotGone()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.mp4", 100);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        await kit.Store.MarkUploadingAsync("a.mp4", "/api/v1/uploads/abc", 30, CancellationToken.None);
        var before = await kit.ItemAsync("a.mp4");

        kit.Media.ChangeFile("a.mp4", new byte[500]); // the phone writes to it again ...
        kit.Media.SetPending("a.mp4", true);          // ... and says so
        var scan = await kit.ScanAsync();

        Assert.Equal(1, scan.PendingSkipped);
        Assert.Equal(0, scan.ChangedItems + scan.GoneItems);
        Assert.Empty(scan.AbandonedUploads);
        Assert.Equal(before, await kit.ItemAsync("a.mp4"));
    }

    [Fact]
    public async Task AScanThatCannotReadTheWholeList_ChangesNothing()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        kit.AddFile("b.jpg");
        kit.AddFile("c.jpg");
        await kit.ScanAsync();

        var brokenList = new BrokenListMedia(kit.Media, itemsBeforeTheBreak: 1);
        await Assert.ThrowsAsync<IOException>(() => PhoneScanner.ScanAsync(brokenList, kit.Store, BackupChoice.Everything, CancellationToken.None));

        // Two items were not reached, but they must not look "gone".
        Assert.All(await kit.Store.ListAsync(null, includeGone: true, CancellationToken.None), i => Assert.False(i.IsGone));
    }

    [Fact]
    public async Task ACancelledScan_ChangesNothing()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PhoneScanner.ScanAsync(kit.Media, kit.Store, BackupChoice.Everything, cancel.Token));

        Assert.Empty(await kit.Store.ListAsync(null, includeGone: true, CancellationToken.None));
    }

    [Fact]
    public async Task SameIdListedTwice_IsOneItem()
    {
        await using var kit = await BackupTestKit.CreateAsync();

        var scan = await kit.Store.ApplyScanAsync(
            [new PhoneItem("1", "a.jpg", "image/jpeg", 10, 1, null, false), new PhoneItem("1", "a.jpg", "image/jpeg", 20, 2, null, false)],
            BackupChoice.Everything,
            CancellationToken.None);

        Assert.Equal(1, scan.NewItems);
        Assert.Equal(20, (await kit.ItemAsync("1")).SizeBytes);
    }

    [Fact]
    public async Task ListIsNewestFirst()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("old.jpg", modified: new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        kit.AddFile("new.jpg", modified: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        kit.AddFile("middle.jpg", modified: new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await kit.ScanAsync();

        var list = await kit.Store.ListAsync(null, false, CancellationToken.None);

        Assert.Equal(["new.jpg", "middle.jpg", "old.jpg"], list.Select(i => i.ItemId));
    }

    [Fact]
    public async Task TheListSurvivesAnAppRestart()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        await kit.ScanAsync();
        await kit.HashAllAsync();
        await kit.Store.MarkUploadingAsync("a.jpg", "/api/v1/uploads/abc", 55, CancellationToken.None);
        var before = await kit.ItemAsync("a.jpg");

        await kit.ReopenStoreAsync();

        Assert.Equal(before, await kit.ItemAsync("a.jpg"));
    }

    // A pretend phone whose list breaks after a few items.
    private sealed class BrokenListMedia(IPhoneMedia inner, int itemsBeforeTheBreak) : IPhoneMedia
    {
        public bool ReadsOriginals => inner.ReadsOriginals;

        public async IAsyncEnumerable<PhoneItem> ListAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var count = 0;
            await foreach (var item in inner.ListAsync(cancellationToken))
            {
                if (count++ == itemsBeforeTheBreak)
                {
                    throw new IOException("The phone's photo list broke (pretend).");
                }

                yield return item;
            }
        }

        public Task<Stream> OpenReadAsync(string itemId, long fromOffset, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(itemId, fromOffset, cancellationToken);
    }
}
