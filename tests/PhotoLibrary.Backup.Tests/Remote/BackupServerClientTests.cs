using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>The small calls (status, check, forget), against the real server.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class BackupServerClientTests
{
    [Fact]
    public async Task Status_ReadsTheLimitsOfTheRealServer()
    {
        await using var real = await RealServer.StartAsync();
        var client = new BackupServerClient(real.Http);

        var result = await client.GetStatusAsync(CancellationToken.None);

        Assert.True(result.Ok);
        Assert.True(result.Value!.UploadsAccepted);
        Assert.Equal(500, result.Value.MaxHashesPerCheck);
        Assert.Equal(4096L * 1024 * 1024, result.Value.MaxUploadSizeBytes);
        Assert.Contains("image/jpeg", result.Value.AcceptedMimeTypes);
        Assert.Contains("video/mp4", result.Value.AcceptedMimeTypes);
    }

    [Fact]
    public async Task Info_NamesTheServer_SoTheEngineCanCompareItsId()
    {
        await using var real = await RealServer.StartAsync();
        var client = new BackupServerClient(real.Http);

        var result = await client.GetInfoAsync(CancellationToken.None);

        Assert.True(result.Ok);
        Assert.NotNull(result.Value!.ServerId);
        Assert.True(result.Value.SetupDone);
    }

    [Fact]
    public async Task WrongToken_IsLoginEnded()
    {
        await using var real = await RealServer.StartAsync();
        var client = new BackupServerClient(real.NewClient("not-a-real-token"));

        var result = await client.GetStatusAsync(CancellationToken.None);

        Assert.Equal(ServerProblem.LoginEnded, result.Problem);
        Assert.Equal(401, result.StatusCode);
    }

    [Fact]
    public async Task ServerOff_IsCannotReach_AndComesBackWhenTheServerDoes()
    {
        await using var real = await RealServer.StartAsync();
        var client = new BackupServerClient(real.Http);

        real.Faults.ServerDown = true;
        var off = await client.GetInfoAsync(CancellationToken.None);
        real.Faults.ServerDown = false;
        var on = await client.GetInfoAsync(CancellationToken.None);

        Assert.Equal(ServerProblem.CannotReach, off.Problem);
        Assert.True(on.Ok);
    }

    [Fact]
    public async Task Check_ListsOnlyThePhotosTheServerDoesNotHave()
    {
        await using var real = await RealServer.StartAsync();
        var adminId = await real.Server.GetUserIdAsync(ApiTestServer.MemberName);
        var onServer = Photos.Hash(Photos.Make(1));
        var notOnServer = Photos.Hash(Photos.Make(2));
        await real.Server.AddAssetAsync(adminId, onServer);

        var result = await new BackupServerClient(real.Http).CheckAsync([onServer, notOnServer], CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal([notOnServer], result.Value!.Missing);
        Assert.Empty(result.Value.DeletedOnServer);
    }

    [Fact]
    public async Task Check_PhotoInTheTrash_CountsAsBackedUp()
    {
        await using var real = await RealServer.StartAsync();
        var adminId = await real.Server.GetUserIdAsync(ApiTestServer.MemberName);
        var inTrash = Photos.Hash(Photos.Make(1));
        await real.Server.AddAssetAsync(adminId, inTrash, inTrash: true);

        var result = await new BackupServerClient(real.Http).CheckAsync([inTrash], CancellationToken.None);

        Assert.Empty(result.Value!.Missing);
        Assert.Empty(result.Value.DeletedOnServer);
    }

    [Fact]
    public async Task Check_PhotoDeletedForeverOnTheServer_IsListedSeparately()
    {
        await using var real = await RealServer.StartAsync();
        var deleted = Photos.Hash(Photos.Make(1));
        await DeleteForeverAsync(real, deleted);

        var result = await new BackupServerClient(real.Http).CheckAsync([deleted], CancellationToken.None);

        Assert.Empty(result.Value!.Missing);
        Assert.Equal([deleted], result.Value.DeletedOnServer);
    }

    [Fact]
    public async Task Check_MoreThanOneBatchAtOnce_IsRefusedByTheServer()
    {
        await using var real = await RealServer.StartAsync();
        var tooMany = Enumerable.Range(0, 501).Select(i => Photos.Hash(Photos.Make(i))).ToList();

        var result = await new BackupServerClient(real.Http).CheckAsync(tooMany, CancellationToken.None);

        Assert.Equal(ServerProblem.Refused, result.Problem);
        Assert.Equal(400, result.StatusCode);
    }

    [Fact]
    public async Task CheckInBatches_AsksOnceFor500_AndAddsTheAnswersUp()
    {
        await using var real = await RealServer.StartAsync();
        var adminId = await real.Server.GetUserIdAsync(ApiTestServer.MemberName);
        var hashes = Enumerable.Range(0, 1203).Select(i => Photos.Hash(Photos.Make(i))).ToList();
        await real.Server.AddAssetAsync(adminId, hashes[10]);   // in the first batch
        await real.Server.AddAssetAsync(adminId, hashes[700]);  // in the second
        await real.Server.AddAssetAsync(adminId, hashes[1202]); // in the third
        await DeleteForeverAsync(real, hashes[5]);

        var result = await new BackupServerClient(real.Http).CheckInBatchesAsync(hashes, batchSize: 500, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(3, real.Faults.Seen.Count(r => r.Path.EndsWith("/assets/check", StringComparison.Ordinal)));
        Assert.Equal(1203 - 3 - 1, result.Value!.Missing.Count);
        Assert.DoesNotContain(hashes[10], result.Value.Missing);
        Assert.Contains(hashes[11], result.Value.Missing);
        Assert.Equal([hashes[5]], result.Value.DeletedOnServer);
    }

    [Fact]
    public async Task CheckInBatches_StopsAtTheFirstProblem()
    {
        await using var real = await RealServer.StartAsync();
        var hashes = Enumerable.Range(0, 30).Select(i => Photos.Hash(Photos.Make(i))).ToList();
        var client = new BackupServerClient(real.Http);
        real.Faults.ServerDown = true;

        var result = await client.CheckInBatchesAsync(hashes, batchSize: 10, CancellationToken.None);

        Assert.Equal(ServerProblem.CannotReach, result.Problem);
        Assert.Null(result.Value);
        Assert.Single(real.Faults.Seen); // it did not go on with the other two batches
    }

    [Fact]
    public void Batches_SendEachFingerprintOnce_AndKeepTheOrder()
    {
        var hashes = new[] { "a", "b", "A", "c", "b", "d", "e" };

        var batches = BackupServerClient.Batches(hashes, 2).Select(b => string.Join(",", b)).ToList();

        Assert.Equal(["a,b", "c,d", "e"], batches);
    }

    [Fact]
    public async Task Forget_RemovesTheMemoryOfADeletedPhoto_SoItIsMissingAgain()
    {
        await using var real = await RealServer.StartAsync();
        var deleted = Photos.Hash(Photos.Make(1));
        var neverSeen = Photos.Hash(Photos.Make(2));
        await DeleteForeverAsync(real, deleted);
        var client = new BackupServerClient(real.Http);

        var forget = await client.ForgetAsync([deleted, neverSeen], batchSize: 500, CancellationToken.None);
        var check = await client.CheckAsync([deleted], CancellationToken.None);

        Assert.True(forget.Ok);
        Assert.Equal(1, forget.Value); // the one that was not remembered adds nothing
        Assert.Equal([deleted], check.Value!.Missing);
        Assert.Empty(check.Value.DeletedOnServer);
    }

    [Fact]
    public async Task Forget_InBatches_AddsUpTheCounts()
    {
        await using var real = await RealServer.StartAsync();
        var hashes = Enumerable.Range(0, 5).Select(i => Photos.Hash(Photos.Make(i))).ToList();
        foreach (var hash in hashes)
        {
            await DeleteForeverAsync(real, hash);
        }

        var forget = await new BackupServerClient(real.Http).ForgetAsync(hashes, batchSize: 2, CancellationToken.None);

        Assert.Equal(5, forget.Value);
        Assert.Equal(3, real.Faults.Seen.Count(r => r.Path.EndsWith("/deleted/forget", StringComparison.Ordinal)));
    }

    private static async Task DeleteForeverAsync(RealServer real, string hash)
    {
        var adminId = await real.Server.GetUserIdAsync(ApiTestServer.MemberName);
        await real.Server.WithDatabaseAsync(async (db, _) =>
        {
            db.DeletedFingerprints.Add(new DeletedFingerprint { OwnerId = adminId, Sha256 = hash, DeletedAtUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
    }
}
