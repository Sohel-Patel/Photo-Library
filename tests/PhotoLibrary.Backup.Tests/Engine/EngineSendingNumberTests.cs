using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Tests.Remote;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>"Sending 5 of 669": the total is every item of the run, not the size of the server's batch (task 3.9b, owner's note).</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class EngineSendingNumberTests
{
    [Fact]
    public async Task SendingNumbers_CountAllItemsOfTheRun_NotTheBatch()
    {
        // 7 new photos and a server that takes 3 fingerprints per check: 3 batches, but ONE total of 7.
        await using var h = await EngineHarness.StartAsync(new HarnessSettings { ServerSettings = new Dictionary<string, string?> { ["MaxHashesPerCheck"] = "3" } });
        for (var i = 1; i <= 7; i++)
        {
            h.AddPhoto($"p{i}.jpg", seed: i);
        }

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        var sending = h.Progress.Reports.Where(r => r.Stage == BackupStage.Uploading).ToList();
        Assert.All(sending, r => Assert.Equal(7, r.ItemCount));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], sending.Select(r => r.ItemNumber).Distinct().Order().ToArray());
    }

    [Fact]
    public async Task SendingNumbers_CountItemsTheServerAlreadyHas_AsDone()
    {
        // 5 photos, 2 of them already on the server: the 3 that are sent are the items 3, 4 and 5 of 5.
        await using var h = await EngineHarness.StartAsync();
        var known1 = h.AddPhoto("a.jpg", seed: 1);
        var known2 = h.AddPhoto("b.jpg", seed: 2);
        for (var i = 3; i <= 5; i++)
        {
            h.AddPhoto($"p{i}.jpg", seed: i);
        }

        await h.UploadToServerAsync(h.BytesOf(known1), "a.jpg");
        await h.UploadToServerAsync(h.BytesOf(known2), "b.jpg");

        Assert.Equal(BackupRunKind.Complete, (await h.RunAsync()).Kind);

        var sending = h.Progress.Reports.Where(r => r.Stage == BackupStage.Uploading).ToList();
        Assert.All(sending, r => Assert.Equal(5, r.ItemCount));
        Assert.Equal([3, 4, 5], sending.Select(r => r.ItemNumber).Distinct().Order().ToArray());
    }

    [Theory]
    [InlineData(1, 669, 1, 669)]   // the first of 669
    [InlineData(669, 669, 669, 669)]
    [InlineData(0, 10, 1, 10)]     // never below 1
    [InlineData(12, 10, 12, 12)]   // never a place above the total
    public void TheNumber_IsNeverBelowOne_AndNeverAboveTheTotal(int place, int total, int expectedNumber, int expectedTotal)
    {
        var number = SendingNumber.Of(place, total);

        Assert.Equal(expectedNumber, number.Number);
        Assert.Equal(expectedTotal, number.Total);
    }
}
