using Microsoft.Data.Sqlite;

using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests.Storage;

/// <summary>Task 3.8a: the list keeps the phone's "date taken", upgrades a list of task 3.7, and adds up the bytes still to send.</summary>
public sealed class BackupListTakenDateTests
{
    private static void RunSql(string databasePath, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task DateTaken_IsKept_AndAChangeOfItAloneDoesNotMakeTheFileNew()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        kit.Media.SetTaken("a.jpg", 1_600_000_000_000);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        Assert.Equal(1_600_000_000_000, (await kit.ItemAsync("a.jpg")).TakenMs);

        kit.Media.SetTaken("a.jpg", 1_700_000_000_000);
        var scan = await kit.ScanAsync();

        var item = await kit.ItemAsync("a.jpg");
        Assert.Equal(1, scan.RenamedItems);
        Assert.Equal(0, scan.ChangedItems);
        Assert.Equal(1_700_000_000_000, item.TakenMs);
        Assert.Equal(BackupItemState.Hashed, item.State);
        Assert.True(item.HasValidFingerprint); // the file is not read again
    }

    [Fact]
    public async Task UploadDate_IsTheDateTaken_OrTheModifiedDateWhenThePhoneDoesNotKnowIt()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("with.jpg", 100, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        kit.AddFile("without.jpg", 100, new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        kit.Media.SetTaken("with.jpg", 1_600_000_000_000);
        await kit.ScanAsync();

        Assert.Equal(1_600_000_000_000, (await kit.ItemAsync("with.jpg")).UploadDateMs);
        var without = await kit.ItemAsync("without.jpg");
        Assert.Null(without.TakenMs);
        Assert.Equal(without.ModifiedMs, without.UploadDateMs);
    }

    [Fact]
    public async Task ListOfTask37_IsUpgraded_AndKeepsItsStatesAndFingerprints()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        var before = await kit.ItemAsync("a.jpg");

        // Make the file look like one written by task 3.7 (layout 1: no TakenMs column, and none of the columns that came later).
        await kit.Store.DisposeAsync();
        RunSql(kit.DatabasePath, "ALTER TABLE Items DROP COLUMN TakenMs; ALTER TABLE Items DROP COLUMN Folder; ALTER TABLE Items DROP COLUMN OutsideChoiceUtc; ALTER TABLE Items DROP COLUMN WaitingSinceUtc; ALTER TABLE Runs DROP COLUMN StartedBy; UPDATE Meta SET Value = '1' WHERE Key = 'SchemaVersion'");

        await kit.ReopenStoreAsync();

        var after = await kit.ItemAsync("a.jpg");
        Assert.Equal(BackupItemState.Hashed, after.State);
        Assert.Equal(before.Sha256, after.Sha256);
        Assert.True(after.HasValidFingerprint);
        Assert.Null(after.TakenMs);

        await kit.Store.DisposeAsync();
        using (var connection = new SqliteConnection($"Data Source={kit.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Value FROM Meta WHERE Key = 'SchemaVersion'";
            Assert.Equal(BackupStore.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), command.ExecuteScalar());
        }

        await kit.ReopenStoreAsync(); // opening an upgraded list again changes nothing
        Assert.Equal(before.Sha256, (await kit.ItemAsync("a.jpg")).Sha256);
    }

    [Fact]
    public async Task WaitingBytes_CountOnlyWhatIsStillToSend()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("new.jpg", 100);
        kit.AddFile("half.jpg", 200);
        kit.AddFile("done.jpg", 50);
        kit.AddFile("gone.jpg", 1_000);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        await kit.Store.MarkUploadingAsync("half.jpg", "/api/v1/uploads/abc", 0, CancellationToken.None);
        await kit.Store.SaveOffsetAsync("half.jpg", 64, CancellationToken.None);
        await kit.Store.MarkConfirmedAsync("done.jpg", sentByThisPhone: true, CancellationToken.None);
        kit.Media.RemoveFile("gone.jpg");
        await kit.ScanAsync();

        var waiting = await kit.Store.SumWaitingBytesAsync(CancellationToken.None);

        Assert.Equal(100 + (200 - 64), waiting); // not the confirmed file, not the one gone from the phone
    }
}
