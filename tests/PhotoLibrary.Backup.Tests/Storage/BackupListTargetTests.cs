using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests.Storage;

public class BackupListTargetTests
{
    private static readonly BackupTarget ServerOne = new("server-1", "anna");

    // Four items: "done" confirmed, "half" half uploaded, "big" too big (all three with a valid fingerprint) and "fresh" (never fingerprinted).
    private static async Task<BackupTestKit> KitWithABackupToServerOneAsync()
    {
        var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("done.jpg");
        kit.AddFile("half.jpg");
        kit.AddFile("big.mp4");
        await kit.Store.BindTargetAsync(ServerOne, CancellationToken.None);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        kit.AddFile("fresh.jpg");
        await kit.ScanAsync();

        await kit.Store.MarkConfirmedAsync("done.jpg", true, CancellationToken.None);
        await kit.Store.MarkUploadingAsync("half.jpg", "/api/v1/uploads/abc", 50, CancellationToken.None);
        await kit.Store.MarkTooBigAsync("big.mp4", CancellationToken.None);
        return kit;
    }

    [Fact]
    public async Task FirstUse_OnlyRemembersTheServerAndAccount()
    {
        await using var kit = await BackupTestKit.CreateAsync();

        var binding = await kit.Store.BindTargetAsync(ServerOne, CancellationToken.None);

        Assert.False(binding.WasReset);
        Assert.Equal(ServerOne, await kit.Store.GetTargetAsync(CancellationToken.None));
    }

    [Fact]
    public async Task SameServerAndAccount_KeepsEveryState()
    {
        await using var kit = await KitWithABackupToServerOneAsync();
        var before = await kit.Store.ListAsync(null, true, CancellationToken.None);

        var binding = await kit.Store.BindTargetAsync(ServerOne, CancellationToken.None);

        Assert.False(binding.WasReset);
        Assert.Equal(before, await kit.Store.ListAsync(null, true, CancellationToken.None));
    }

    [Fact]
    public async Task SameAccountWrittenInOtherLetterCase_IsTheSameAccount()
    {
        await using var kit = await KitWithABackupToServerOneAsync();

        var binding = await kit.Store.BindTargetAsync(new BackupTarget("server-1", "ANNA"), CancellationToken.None);

        Assert.False(binding.WasReset);
    }

    [Fact]
    public async Task AnotherServer_ForgetsWhatTheOldServerConfirmed_ButKeepsTheFingerprints()
    {
        await using var kit = await KitWithABackupToServerOneAsync();
        var shaBefore = (await kit.ItemAsync("done.jpg")).Sha256;

        var binding = await kit.Store.BindTargetAsync(new BackupTarget("server-2", "anna"), CancellationToken.None);

        Assert.True(binding.WasReset);
        Assert.Equal(3, binding.ItemsReset); // done, half and big had something to forget

        var done = await kit.ItemAsync("done.jpg");
        Assert.Equal(BackupItemState.Hashed, done.State);
        Assert.Equal(shaBefore, done.Sha256); // nothing has to be read again
        Assert.True(done.HasValidFingerprint);
        Assert.Null(done.ConfirmedUtc);
        Assert.False(done.SentByThisPhone);

        var half = await kit.ItemAsync("half.jpg");
        Assert.Equal(BackupItemState.Hashed, half.State);
        Assert.Null(half.UploadPath);
        Assert.Equal(0, half.LastOffset);

        Assert.Equal(BackupItemState.Hashed, (await kit.ItemAsync("big.mp4")).State);
        Assert.Equal(BackupItemState.New, (await kit.ItemAsync("fresh.jpg")).State); // never had a fingerprint
        Assert.Equal(new BackupTarget("server-2", "anna"), await kit.Store.GetTargetAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AnotherAccountOnTheSameServer_ResetsToo()
    {
        await using var kit = await KitWithABackupToServerOneAsync();

        var binding = await kit.Store.BindTargetAsync(new BackupTarget("server-1", "ben"), CancellationToken.None);

        Assert.True(binding.WasReset);
        Assert.Equal(BackupItemState.Hashed, (await kit.ItemAsync("done.jpg")).State);
    }

    [Fact]
    public async Task NotAcceptedMarks_AreForgottenOnAnotherServer()
    {
        await using var kit = await KitWithABackupToServerOneAsync();
        await kit.Store.MarkNotAcceptedAsync("done.jpg", NotAcceptedReason.Refused, CancellationToken.None);

        await kit.Store.BindTargetAsync(new BackupTarget("server-2", "anna"), CancellationToken.None);

        var done = await kit.ItemAsync("done.jpg");
        Assert.Equal(BackupItemState.Hashed, done.State);
        Assert.Null(done.NotAcceptedReason);
        Assert.Null(done.NotAcceptedAtUtc);
    }

    [Fact]
    public async Task HistoryRows_AreKeptWhenTheServerChanges()
    {
        await using var kit = await KitWithABackupToServerOneAsync();
        kit.Media.RemoveFile("done.jpg");
        await kit.ScanAsync();

        await kit.Store.BindTargetAsync(new BackupTarget("server-2", "anna"), CancellationToken.None);

        var done = await kit.ItemAsync("done.jpg");
        Assert.True(done.IsGone);
        Assert.Equal(BackupItemState.Hashed, done.State);
    }

    [Fact]
    public async Task Target_IsRemembered_AfterAnAppRestart()
    {
        await using var kit = await KitWithABackupToServerOneAsync();
        await kit.ReopenStoreAsync();

        Assert.Equal(ServerOne, await kit.Store.GetTargetAsync(CancellationToken.None));
        Assert.False((await kit.Store.BindTargetAsync(ServerOne, CancellationToken.None)).WasReset);
    }
}
