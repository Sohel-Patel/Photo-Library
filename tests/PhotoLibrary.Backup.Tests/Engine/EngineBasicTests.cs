using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Remote;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>The normal day of the engine, against the real server: new photos go up, known ones do not, the second run costs nothing.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class EngineBasicTests
{
    [Fact]
    public async Task NewPhoto_IsUploadedAndConfirmed()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("DCIM/a.jpg", seed: 1);

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, result.ItemsUploaded);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.True(item.SentByThisPhone);
        Assert.Equal(1, h.UploadStarts);
    }

    [Fact]
    public async Task PhotoTheServerAlreadyHas_IsNotUploaded_ButIsConfirmed()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1);
        await h.UploadToServerAsync(h.BytesOf(id)); // another phone (or the web page) sent it first
        var startsBefore = h.UploadStarts;

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(startsBefore, h.UploadStarts);
        Assert.Equal(0, result.ItemsUploaded);
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.False(item.SentByThisPhone); // the server already had the bytes
    }

    [Fact]
    public async Task SecondRun_ReadsNoFile_UploadsNothing_AndAsksOneCheckPerBatch()
    {
        // 7 photos and a server that takes 3 fingerprints per check: 3 checks.
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ServerSettings = new Dictionary<string, string?> { ["MaxHashesPerCheck"] = "3" } });
        for (var i = 1; i <= 7; i++)
        {
            h.AddPhoto($"p{i}.jpg", seed: i);
        }

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);
        h.Phone.Reset();
        var startsBefore = h.UploadStarts;
        var checksBefore = h.Checks;

        var second = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, second.Kind);
        Assert.Equal(0, h.Phone.TotalBytesRead);
        Assert.Equal(startsBefore, h.UploadStarts);
        Assert.Equal(3, h.Checks - checksBefore);
        Assert.Equal(0, second.ItemsUploaded);
    }

    [Fact]
    public async Task NewestPhotosGoFirst()
    {
        // One fingerprint per check, so each photo is read, checked and sent before the next one is looked at.
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ServerSettings = new Dictionary<string, string?> { ["MaxHashesPerCheck"] = "1" } });
        h.AddPhoto("old.jpg", seed: 1, modified: new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        h.AddPhoto("newest.jpg", seed: 2, modified: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        h.AddPhoto("middle.jpg", seed: 3, modified: new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero));

        await h.RunAsync();

        var firstOpens = h.Phone.Opens.Select(o => o.ItemId).Distinct().ToList();
        Assert.Equal(["newest.jpg", "middle.jpg", "old.jpg"], firstOpens);
    }

    [Fact]
    public async Task SamePhotoTwiceOnThePhone_IsSentOnce_AndBothAreConfirmed()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("DCIM/camera.jpg", seed: 1);
        File.Copy(Path.Combine(h.Kit.PhoneFolder, "DCIM/camera.jpg"), Path.Combine(h.Kit.PhoneFolder, "WhatsApp.jpg")); // the copy of another app

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(1, h.UploadStarts);
        var items = new[] { await h.Kit.ItemAsync("DCIM/camera.jpg"), await h.Kit.ItemAsync("WhatsApp.jpg") };
        Assert.All(items, i => Assert.Equal(BackupItemState.Confirmed, i.State));
        Assert.Equal(1, items.Count(i => i.SentByThisPhone)); // only one of them was really sent
        Assert.Equal(2, result.ItemsConfirmed);
    }

    [Fact]
    public async Task PhotoInTheServersTrash_IsStillBackedUp_AndIsNotSentAgain()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1);
        await h.RunAsync();
        await h.MoveToTrashOnServerAsync();

        var second = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, second.Kind);
        Assert.Equal(1, h.UploadStarts);
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(id)).State);
    }

    [Fact]
    public async Task PhotoDeletedForeverOnTheServer_IsNotUploaded_AndIsMarkedDeletedOnTheServer()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1);
        await h.AddDeletedForeverOnServerAsync(Photos.Hash(h.BytesOf(id)));

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind); // "deleted on purpose" does not block "Backup complete"
        Assert.Equal(0, h.UploadStarts);
        Assert.Equal(BackupItemState.DeletedOnServer, (await h.Kit.ItemAsync(id)).State);
        Assert.Equal(1, (await h.Engine.GetSummaryAsync(default)).DeletedOnServer);
    }

    [Fact]
    public async Task BackUpAgain_MakesTheServerForget_AndThePhotoIsUploadedByTheNextRun()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1);
        var sha = Photos.Hash(h.BytesOf(id));
        await h.AddDeletedForeverOnServerAsync(sha);
        await h.RunAsync();

        var putBack = await h.Engine.BackUpAgainAsync([sha], default);

        Assert.Equal(1, putBack);
        Assert.Equal(BackupItemState.Hashed, (await h.Kit.ItemAsync(id)).State);
        var result = await h.RunAsync();
        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
        Assert.Equal(BackupItemState.Confirmed, (await h.Kit.ItemAsync(id)).State);
    }

    [Fact]
    public async Task ServerLostAConfirmedPhoto_ItIsUploadedAgain()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1);
        await h.RunAsync();
        await h.RemoveAssetRowsFromServerAsync(); // a lost database, a restored backup
        Assert.False(await h.ServerHasAsync(h.BytesOf(id)));

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(2, h.UploadStarts);
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task EditedPhoto_IsUploadedInAdditionToTheOriginal()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1, size: 3_000);
        await h.RunAsync();

        h.Folder.ChangeFile(id, Photos.Make(2, 3_500)); // a crop or a filter: other bytes
        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(2, h.UploadStarts);
        Assert.Equal(2, await h.ServerAssetCountAsync()); // the original stays on the server
        Assert.True(await h.ServerHasAsync(h.BytesOf(id)));
    }

    [Fact]
    public async Task AnotherAccount_KeepsTheFingerprints_NothingIsReadAgain()
    {
        await using var h = await EngineHarness.StartAsync();
        var id = h.AddPhoto("a.jpg", seed: 1);
        await h.RunAsync();
        h.Phone.Reset();

        h.Target = h.Target with { UserName = "someone-else" };
        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind);
        Assert.Equal(0, h.Phone.TotalBytesRead); // the fingerprint does not depend on the account
        var item = await h.Kit.ItemAsync(id);
        Assert.Equal(BackupItemState.Confirmed, item.State);
        Assert.False(item.SentByThisPhone); // asked the server again; it had the photo already
    }
}
