using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Remote;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>Task 5.2c: the engine follows the backup choice ("Camera only" or "Everything"), and never deletes a photo because the choice changed.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class EngineChoiceTests
{
    private const string Camera = "DCIM/Camera/";
    private const string WhatsApp = "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/";

    private static Task<BackupSummary> SummaryAsync(EngineHarness h) => h.Engine.GetSummaryAsync(default);

    private static Task<ServerResult<TusOffset>> HeadAsync(EngineHarness h, string uploadPath) =>
        new TusClient(h.Server.StableHttp).GetOffsetAsync(uploadPath, default);

    /// <summary>A run that is stopped in the middle of its upload, so the item has a half upload on the server. Returns the item.</summary>
    private static async Task<BackupItemInfo> StopInTheMiddleOfAnUploadAsync(EngineHarness h, string id)
    {
        using var stop = new CancellationTokenSource();
        h.Faults.AfterWrite = _ =>
        {
            if (h.PatchCount == 2)
            {
                stop.Cancel();
            }
        };
        Assert.Equal(BackupRunKind.Stopped, (await h.RunAsync(stop.Token)).Kind);
        h.Faults.AfterWrite = null;

        var half = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Uploading, half.State);
        Assert.True((await HeadAsync(h, half.UploadPath!)).Ok); // the server really has a half upload
        return half;
    }

    // ---------------------------------------------------------------- what is taken

    [Fact]
    public async Task CameraOnly_UploadsOnlyCameraItems()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        var photo = h.AddPhoto(Camera + "a.jpg", seed: 1);
        var sony = h.AddPhoto("DCIM/100ANDRO/b.jpg", seed: 2);
        var whatsApp = h.AddPhoto(WhatsApp + "w.jpg", seed: 3);
        var screenshot = h.AddPhoto("DCIM/Screenshots/s.jpg", seed: 4);

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal("Backup complete.", result.Message);
        Assert.Equal(2, result.ItemsUploaded);
        Assert.Equal(2, await h.ServerAssetCountAsync());
        Assert.True(await h.ServerHasAsync(h.BytesOf(photo)));
        Assert.True(await h.ServerHasAsync(h.BytesOf(sony)));
        Assert.Equal(0, h.Phone.BytesRead(whatsApp)); // not even read
        Assert.Equal(0, h.Phone.BytesRead(screenshot));
    }

    [Fact]
    public async Task CameraOnly_WhatsAppItems_AreNotGone_AndNotWaiting()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        var whatsApp = h.AddPhoto(WhatsApp + "w.jpg", seed: 2);

        await h.RunAsync();

        var item = await h.Kit.ItemAsync(whatsApp);
        Assert.False(item.IsGone);
        Assert.True(item.IsOutsideChoice);
        var summary = await SummaryAsync(h);
        Assert.Equal(0, summary.Waiting);
        Assert.Equal(0, summary.WaitingBytes);
        Assert.Equal(1, summary.BackedUp);
        Assert.Equal(1, summary.OutsideChoiceCount);
        Assert.False(summary.NothingInChoice);
    }

    [Fact]
    public async Task BackupComplete_MeansEveryItemInTheChoice()
    {
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ServerSettings = new Dictionary<string, string?> { ["MaxUploadSizeMb"] = "1" } });
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        h.AddPhoto(WhatsApp + "big.jpg", seed: 2, size: 1_500_000); // too big for the server, but outside: nobody hears about it
        var strange = h.AddPhoto("Download/strange.jpg", seed: 3);
        h.Folder.SetMimeType(strange, "application/x-strange");

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal("Backup complete.", result.Message);
        var summary = await SummaryAsync(h);
        Assert.Equal(0, summary.TooBig);
        Assert.Equal(0, summary.NotAccepted);

        // A camera photo that is not sent yet still counts as waiting.
        h.AddPhoto(Camera + "b.jpg", seed: 4);
        await h.Kit.ScanAsync(BackupChoice.CameraOnly);
        Assert.Equal(1, (await SummaryAsync(h)).Waiting);
    }

    [Fact]
    public async Task SamePhotoInCameraAndWhatsApp_IsUploadedOnce()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        h.AddPhoto(WhatsApp + "a.jpg", seed: 1); // the very same bytes

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);
        h.Choice = BackupChoice.Everything;
        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        Assert.Equal(1, h.UploadStarts);
        Assert.Equal(1, await h.ServerAssetCountAsync());
        Assert.Equal(1, (await SummaryAsync(h)).BackedUp);
    }

    // ---------------------------------------------------------------- Everything -> Camera only

    [Fact]
    public async Task SwitchToCameraOnly_DeletesNothingOnTheServer()
    {
        await using var h = await EngineHarness.StartAsync();
        var photo = h.AddPhoto(Camera + "a.jpg", seed: 1);
        var whatsApp = h.AddPhoto(WhatsApp + "w.jpg", seed: 2);
        await h.RunAsync();

        h.Choice = BackupChoice.CameraOnly;
        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        Assert.Equal(2, await h.ServerAssetCountAsync());
        Assert.True(await h.ServerHasAsync(h.BytesOf(whatsApp)));
        Assert.Equal(0, h.Faults.Count("DELETE"));
        Assert.True(File.Exists(Path.Combine(h.Kit.PhoneFolder, photo))); // and nothing on the phone
        Assert.True(File.Exists(Path.Combine(h.Kit.PhoneFolder, whatsApp)));
    }

    [Fact]
    public async Task BackedUpItemsOutsideTheChoice_StillCountAsBackedUp()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        var sent = h.AddPhoto(WhatsApp + "w1.jpg", seed: 2);
        await h.RunAsync();
        h.AddPhoto(WhatsApp + "w2.jpg", seed: 3); // arrives after the switch

        h.Choice = BackupChoice.CameraOnly;
        await h.RunAsync();

        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(sent)).State);
        var summary = await SummaryAsync(h);
        Assert.Equal(2, summary.BackedUp); // the camera photo and w1
        Assert.Equal(2, summary.OutsideChoiceCount);
        Assert.Equal([new AlbumCount("WhatsApp Images", 1)], summary.NotBackedUpAlbums); // w1 is safe, only w2 is not backed up
    }

    [Fact]
    public async Task SwitchToCameraOnly_StopsAHalfUploadOfAWhatsAppItem()
    {
        await using var h = await EngineHarness.StartAsync();
        var whatsApp = h.AddPhoto(WhatsApp + "w.jpg", seed: 1, size: 100_000);
        var half = await StopInTheMiddleOfAnUploadAsync(h, whatsApp);
        h.AddPhoto(Camera + "a.jpg", seed: 2);

        h.Choice = BackupChoice.CameraOnly;
        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        Assert.Equal(1, h.Faults.Count("DELETE"));
        Assert.Equal(ServerProblem.NotFound, (await HeadAsync(h, half.UploadPath!)).Problem); // the half upload is gone from the server
        var item = await h.Kit.ItemAsync(whatsApp);
        Assert.Equal(BackupItemState.Hashed, item.State);
        Assert.Null(item.UploadPath);
        Assert.Equal(half.Sha256, item.Sha256); // the fingerprint stays
        Assert.Equal(0, item.Tries);
        Assert.Equal(1, await h.ServerAssetCountAsync());
    }

    [Theory]
    [InlineData("outside the choice")]
    [InlineData("gone from the phone")]
    [InlineData("changed on the phone")]
    public async Task HalfUploadToDrop_WhenThePhoneIsOffline_IsForgotten_AndTheBackupGoesOn(string why)
    {
        await using var h = await EngineHarness.StartAsync();
        var whatsApp = h.AddPhoto(WhatsApp + "w.jpg", seed: 1, size: 100_000);
        await StopInTheMiddleOfAnUploadAsync(h, whatsApp);
        var photo = h.AddPhoto(Camera + "a.jpg", seed: 2);
        switch (why)
        {
            case "outside the choice":
                h.Choice = BackupChoice.CameraOnly;
                break;
            case "gone from the phone":
                h.Folder.RemoveFile(whatsApp);
                break;
            default:
                h.Folder.ChangeFile(whatsApp, Photos.Make(3, 3_000));
                break;
        }

        // The connection is lost exactly when the half upload should be dropped, and is back a moment later.
        h.Faults.OnRequest = (method, _) => h.Faults.ServerDown = method == "DELETE";
        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind); // no error and no waiting: the server clears old half uploads by itself
        Assert.Equal(1, h.Faults.Count("DELETE")); // asked once
        Assert.True(await h.ServerHasAsync(h.BytesOf(photo)));
        var item = await h.Kit.ItemAsync(whatsApp);
        Assert.NotEqual(BackupItemState.Uploading, item.State);
        Assert.Null(item.UploadPath);
        Assert.Equal(0, item.Tries);

        await h.RunAsync(); // and the next run does not ask again
        Assert.Equal(1, h.Faults.Count("DELETE"));
    }

    // ---------------------------------------------------------------- Camera only -> Everything

    [Fact]
    public async Task SwitchBackToEverything_ReadsNoUnchangedFile_AndAsksTheServerOnce()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        h.AddPhoto(WhatsApp + "w.jpg", seed: 2);
        await h.RunAsync();
        h.Choice = BackupChoice.CameraOnly;
        await h.RunAsync();

        h.Phone.Reset();
        var checksBefore = h.Checks;
        var startsBefore = h.UploadStarts;
        h.Choice = BackupChoice.Everything;
        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        Assert.Equal(0, h.Phone.TotalBytesRead);
        Assert.Equal(checksBefore + 1, h.Checks);
        Assert.Equal(startsBefore, h.UploadStarts);
        Assert.Equal(0, (await SummaryAsync(h)).OutsideChoiceCount);
    }

    [Fact]
    public async Task SwitchBackToEverything_UploadsOnlyWhatIsMissing()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        var whatsApp = h.AddPhoto(WhatsApp + "w.jpg", seed: 2);
        await h.RunAsync();

        h.Choice = BackupChoice.Everything;
        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, result.ItemsUploaded);
        Assert.True(await h.ServerHasAsync(h.BytesOf(whatsApp)));
        Assert.Equal(2, (await SummaryAsync(h)).BackedUp);
    }

    // ---------------------------------------------------------------- photos that move, or are deleted

    [Theory]
    [InlineData(false)] // Android 10: a moved photo looks the same
    [InlineData(true)]  // Android 11 and newer: a moved photo gets a new "generation"
    public async Task PhotoMovedOutOfTheCameraFolder_AfterItsBackup_StillCountsAsBackedUp(bool newGeneration)
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        var moved = h.AddPhoto(Camera + "b.jpg", seed: 2);
        h.Folder.SetGeneration(moved, 10);
        await h.RunAsync();

        h.Folder.MoveTo(moved, "Pictures/Holiday/");
        if (newGeneration)
        {
            h.Folder.SetGeneration(moved, 11);
        }

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);
        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind); // and it stays so

        var item = await h.Kit.ItemAsync(moved);
        Assert.True(item.IsOutsideChoice);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        var summary = await SummaryAsync(h);
        Assert.Equal(2, summary.BackedUp);
        Assert.Empty(summary.NotBackedUpAlbums);
        Assert.Equal(2, await h.ServerAssetCountAsync());

        // Back in the camera folder it is part of the choice again: the server is asked, and nothing is sent twice.
        h.Folder.MoveTo(moved, Camera);
        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);
        item = await h.Kit.ItemAsync(moved);
        Assert.False(item.IsOutsideChoice);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.True(item.HasValidFingerprint);
        Assert.Equal(2, h.UploadStarts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PhotoMovedIntoTheCameraFolder_BecomesPartOfTheChoice(bool newGeneration)
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        var moved = h.AddPhoto("Download/b.jpg", seed: 2);
        h.Folder.SetGeneration(moved, 10);
        await h.RunAsync();
        Assert.False(await h.ServerHasAsync(h.BytesOf(moved)));

        h.Folder.MoveTo(moved, Camera);
        if (newGeneration)
        {
            h.Folder.SetGeneration(moved, 11);
        }

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        Assert.True(await h.ServerHasAsync(h.BytesOf(moved)));
        Assert.False((await h.Kit.ItemAsync(moved)).IsOutsideChoice);
        var summary = await SummaryAsync(h);
        Assert.Equal(2, summary.BackedUp);
        Assert.Equal(0, summary.OutsideChoiceCount);
    }

    [Fact]
    public async Task ItemMovedOutOfTheCameraFolderWhileItIsSent_IsLeftAlone_AndGetsNoTry()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        var moved = h.AddNotAPhoto(Camera + "b.jpg"); // the server does not keep it, so the engine looks at the phone again
        h.Faults.OnRequest = (method, path) =>
        {
            if (method == "POST" && path.TrimEnd('/').EndsWith("/uploads", StringComparison.Ordinal))
            {
                h.Folder.MoveTo(moved, "Pictures/Holiday/");
            }
        };

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(0, result.ItemsNotAccepted);
        var item = await h.Kit.ItemAsync(moved);
        Assert.True(item.IsOutsideChoice);
        Assert.Equal(0, item.Tries);
    }

    [Fact]
    public async Task RealDeletion_IsStillGone_NotOutsideChoice()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        var photo = h.AddPhoto(Camera + "a.jpg", seed: 1);
        h.AddPhoto(Camera + "b.jpg", seed: 2);
        var whatsApp = h.AddPhoto(WhatsApp + "w.jpg", seed: 3);
        await h.RunAsync();

        h.Folder.RemoveFile(photo);
        h.Folder.RemoveFile(whatsApp);
        await h.RunAsync();

        Assert.True((await h.Kit.ItemAsync(photo)).IsGone);
        Assert.False((await h.Kit.ItemAsync(photo)).IsOutsideChoice);
        Assert.True((await h.Kit.ItemAsync(whatsApp)).IsGone);
        Assert.Equal(2, await h.ServerAssetCountAsync()); // a deletion on the phone deletes nothing on the server
        var summary = await SummaryAsync(h);
        Assert.Equal(0, summary.OutsideChoiceCount); // history rows are not counted
        Assert.Empty(summary.NotBackedUpAlbums);
    }

    // ---------------------------------------------------------------- the summary, and "no camera photos found"

    [Fact]
    public async Task NotBackedUpAlbums_HaveCountsAndNoFileNames()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        h.AddPhoto("Pictures/Screenshots/secret-1.jpg", seed: 2);
        h.AddPhoto(WhatsApp + "secret-2.jpg", seed: 3);
        h.AddPhoto(WhatsApp + "secret-3.jpg", seed: 4);
        await h.RunAsync();

        var albums = (await SummaryAsync(h)).NotBackedUpAlbums;

        Assert.Equal([new AlbumCount("WhatsApp Images", 2), new AlbumCount("Screenshots", 1)], albums); // the biggest first
        Assert.DoesNotContain(albums, a => a.Name.Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NewPhotos_CountAsWaitingOnlyInsideTheChoice()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(Camera + "a.jpg", seed: 1);
        h.AddPhoto(WhatsApp + "w.jpg", seed: 2);
        await h.RunAsync();
        h.AddPhoto(Camera + "b.jpg", seed: 3, size: 5_000); // both arrive after the last backup
        h.AddPhoto(WhatsApp + "w2.jpg", seed: 4);

        var summary = await h.Engine.GetSummaryWithPhoneAsync(BackupChoice.CameraOnly, default);

        Assert.Equal(1, summary.Waiting);
        Assert.Equal(5_000, summary.WaitingBytes);
        Assert.Equal(2, summary.OutsideChoiceCount);
        Assert.Equal([new AlbumCount("WhatsApp Images", 2)], summary.NotBackedUpAlbums);
        Assert.False(summary.NothingInChoice);
    }

    [Fact]
    public async Task CameraOnly_NoCameraItemsButOtherItems_IsReported_AndNotComplete()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(WhatsApp + "w.jpg", seed: 1);

        Assert.True((await h.Engine.GetSummaryWithPhoneAsync(BackupChoice.CameraOnly, default)).NothingInChoice); // before the first backup too
        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.NothingInChoice, result.Kind);
        Assert.False(result.IsComplete);
        Assert.Contains("No camera photos were found", result.Message);
        var notice = BackupNotice.ForEnd(result);
        Assert.DoesNotContain("complete", notice.Title + notice.Text + notice.PublicTitle, StringComparison.OrdinalIgnoreCase);
        var summary = await SummaryAsync(h);
        Assert.True(summary.NothingInChoice);
        Assert.Equal(nameof(BackupRunKind.NothingInChoice), summary.LastRun!.Result);
        Assert.Equal(0, await h.ServerAssetCountAsync());

        // The first camera photo ends the warning.
        h.AddPhoto(Camera + "a.jpg", seed: 2);
        Assert.False((await h.Engine.GetSummaryWithPhoneAsync(BackupChoice.CameraOnly, default)).NothingInChoice);
        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);
        Assert.False((await SummaryAsync(h)).NothingInChoice);
    }

    [Fact]
    public async Task CameraOnly_OnlyOtherItemsThatAreBackedUpAlready_IsStillReported()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto(WhatsApp + "w.jpg", seed: 1);
        await h.RunAsync(); // Everything

        h.Choice = BackupChoice.CameraOnly;

        Assert.Equal(BackupRunKind.NothingInChoice, (await h.RunAsync()).Kind);
        Assert.Equal(1, (await SummaryAsync(h)).BackedUp);
    }

    [Fact]
    public async Task CameraOnly_FirstCameraVideoStillBeingWritten_GetsNoWarning()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;
        h.AddPhoto(WhatsApp + "w.jpg", seed: 1);
        var recording = h.AddPhoto(Camera + "recording.jpg", seed: 2);
        h.Folder.SetPending(recording, true);

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Contains("still being written", result.Message);
        Assert.False((await SummaryAsync(h)).NothingInChoice);
    }

    [Fact]
    public async Task CameraOnly_EmptyPhone_GetsNoWarning()
    {
        await using var h = await EngineHarness.StartAsync();
        h.Choice = BackupChoice.CameraOnly;

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.False((await SummaryAsync(h)).NothingInChoice);
        Assert.False((await h.Engine.GetSummaryWithPhoneAsync(BackupChoice.CameraOnly, default)).NothingInChoice);
    }

    [Fact]
    public async Task Everything_NeverSaysThatNoCameraPhotosWereFound()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto(WhatsApp + "w.jpg", seed: 1);

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        Assert.False((await h.Engine.GetSummaryWithPhoneAsync(BackupChoice.Everything, default)).NothingInChoice);
    }
}
