using Microsoft.Data.Sqlite;

using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests.Storage;

public class BackupListStatesTests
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
    public async Task NewList_HasTheThreeTables_AndNoRoomForATokenOrPassword()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        await kit.Store.DisposeAsync();

        using var connection = new SqliteConnection($"Data Source={kit.DatabasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        var tables = new List<string>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
        }

        Assert.Equal(["Items", "Meta", "Runs"], tables);

        command.CommandText = "SELECT group_concat(name) FROM pragma_table_info('Items')";
        var columns = (string)command.ExecuteScalar()!;
        Assert.DoesNotContain("token", columns, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", columns, StringComparison.OrdinalIgnoreCase);
        connection.Close();

        await kit.ReopenStoreAsync(); // so the kit can close it again
    }

    [Fact]
    public async Task ListWrittenByANewerApp_IsRefused()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        await kit.Store.DisposeAsync();
        RunSql(kit.DatabasePath, "UPDATE Meta SET Value = '99' WHERE Key = 'SchemaVersion'");

        await Assert.ThrowsAsync<InvalidOperationException>(() => BackupStore.OpenAsync(kit.DatabasePath, kit.Time, CancellationToken.None));

        RunSql(kit.DatabasePath, $"UPDATE Meta SET Value = '{BackupStore.SchemaVersion}' WHERE Key = 'SchemaVersion'"); // put it back so the kit can close its store
        await kit.ReopenStoreAsync();
    }

    [Fact]
    public async Task Upload_IsRememberedWithItsPathAndOffset_AndConfirmationClearsIt()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        await kit.ScanAsync();
        await kit.HashAllAsync();

        await kit.Store.MarkUploadingAsync("a.jpg", "/api/v1/uploads/abc", 0, CancellationToken.None);
        await kit.Store.SaveOffsetAsync("a.jpg", 64, CancellationToken.None);
        var uploading = await kit.ItemAsync("a.jpg");
        Assert.Equal(BackupItemState.Uploading, uploading.State);
        Assert.Equal("/api/v1/uploads/abc", uploading.UploadPath);
        Assert.Equal(64, uploading.LastOffset);
        Assert.Equal(kit.Time.GetUtcNow(), uploading.UploadStartedUtc);

        kit.Time.Advance(TimeSpan.FromMinutes(5));
        await kit.Store.MarkConfirmedAsync("a.jpg", sentByThisPhone: true, CancellationToken.None);
        var confirmed = await kit.ItemAsync("a.jpg");
        Assert.Equal(BackupItemState.Confirmed, confirmed.State);
        Assert.Equal(kit.Time.GetUtcNow(), confirmed.ConfirmedUtc);
        Assert.True(confirmed.SentByThisPhone);
        Assert.Null(confirmed.UploadPath);
        Assert.Equal(0, confirmed.LastOffset);
    }

    [Fact]
    public async Task EveryState_CanBeSaved_AndIsCounted()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        foreach (var name in new[] { "new", "hashed", "uploading", "confirmed", "deleted", "type", "big" })
        {
            kit.AddFile(name + ".jpg");
        }

        await kit.ScanAsync();
        await kit.HashAllAsync();

        // "new.jpg" must stay New: change the file so its fingerprint is dropped again.
        kit.Media.ChangeFile("new.jpg", new byte[7]);
        await kit.ScanAsync();

        await kit.Store.MarkUploadingAsync("uploading.jpg", "/api/v1/uploads/x", 1, CancellationToken.None);
        await kit.Store.MarkConfirmedAsync("confirmed.jpg", false, CancellationToken.None);
        await kit.Store.MarkDeletedOnServerAsync("deleted.jpg", CancellationToken.None);
        await kit.Store.MarkNotAcceptedAsync("type.jpg", NotAcceptedReason.Type, CancellationToken.None);
        await kit.Store.MarkTooBigAsync("big.jpg", CancellationToken.None);

        var counts = await kit.Store.CountByStateAsync(CancellationToken.None);
        foreach (var state in Enum.GetValues<BackupItemState>())
        {
            Assert.Equal(1, counts[state]);
        }

        var type = await kit.ItemAsync("type.jpg");
        Assert.Equal(NotAcceptedReason.Type, type.NotAcceptedReason);
        Assert.Equal(kit.Time.GetUtcNow(), type.NotAcceptedAtUtc);
        Assert.False((await kit.ItemAsync("confirmed.jpg")).SentByThisPhone);
    }

    [Fact]
    public async Task Fingerprint_IsNotSaved_WhenTheRowChangedMeanwhile()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        await kit.ScanAsync();
        var stale = await kit.ItemAsync("a.jpg"); // what the fingerprinter saw

        kit.Media.ChangeFile("a.jpg", new byte[120]);
        await kit.ScanAsync(); // the scan notices the change

        var saved = await kit.Store.SaveFingerprintAsync(stale, new string('a', 64), CancellationToken.None);

        Assert.False(saved);
        Assert.Null((await kit.ItemAsync("a.jpg")).Sha256);
    }

    [Fact]
    public async Task Fingerprint_MustBe64LowerCaseHexCharacters()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        await kit.ScanAsync();
        var item = await kit.ItemAsync("a.jpg");

        await Assert.ThrowsAsync<ArgumentException>(() => kit.Store.SaveFingerprintAsync(item, "ABC", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => kit.Store.SaveFingerprintAsync(item, new string('A', 64), CancellationToken.None));
    }
}
