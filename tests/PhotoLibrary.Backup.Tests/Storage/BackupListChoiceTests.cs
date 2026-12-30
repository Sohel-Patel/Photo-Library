using Microsoft.Data.Sqlite;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests.Storage;

/// <summary>Task 5.2c: the backup list knows the folder of each item and which items the backup choice takes (layout 3 of the file).</summary>
public class BackupListChoiceTests
{
    private const string Camera = "DCIM/Camera/a.jpg";
    private const string WhatsApp = "WhatsApp/Media/WhatsApp Images/w.jpg";

    // One item in every state, a run in the record and a server: everything an upgrade must keep.
    private static async Task<BackupTestKit> KitWithEveryStateAsync()
    {
        var kit = await BackupTestKit.CreateAsync();
        foreach (var name in new[] { "hashed", "uploading", "confirmed", "deleted", "type", "big", "gone" })
        {
            kit.AddFile(name + ".jpg");
        }

        await kit.Store.BindTargetAsync(new BackupTarget("server-1", "anna"), CancellationToken.None);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        kit.AddFile("new.jpg");
        kit.Media.RemoveFile("gone.jpg");
        await kit.ScanAsync();
        await kit.Store.MarkUploadingAsync("uploading.jpg", "/api/v1/uploads/x", 64, CancellationToken.None);
        await kit.Store.MarkConfirmedAsync("confirmed.jpg", true, CancellationToken.None);
        await kit.Store.MarkDeletedOnServerAsync("deleted.jpg", CancellationToken.None);
        await kit.Store.MarkNotAcceptedAsync("type.jpg", NotAcceptedReason.Type, CancellationToken.None);
        await kit.Store.MarkTooBigAsync("big.jpg", CancellationToken.None);
        await kit.Store.BeginRunAsync(new BackupTarget("server-1", "anna"), CancellationToken.None);
        return kit;
    }

    // Closes the list and makes the file look like one written by the app before task 5.2c (layout 2).
    private static async Task MakeLayout2Async(BackupTestKit kit)
    {
        await kit.Store.DisposeAsync();
        Sql(kit.DatabasePath,
            NoLayout4 + "ALTER TABLE Items DROP COLUMN Folder; ALTER TABLE Items DROP COLUMN OutsideChoiceUtc; UPDATE Meta SET Value = '2' WHERE Key = 'SchemaVersion'");
    }

    // The same for the app of version 0.5.0 (layout 3): without the columns of task 5.3b.
    private static async Task MakeLayout3Async(BackupTestKit kit)
    {
        await kit.Store.DisposeAsync();
        Sql(kit.DatabasePath, NoLayout4 + "UPDATE Meta SET Value = '3' WHERE Key = 'SchemaVersion'");
    }

    private const string NoLayout4 = "ALTER TABLE Items DROP COLUMN WaitingSinceUtc; ALTER TABLE Runs DROP COLUMN StartedBy; ";

    private static object? Sql(string database, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static object? Layout(string database) => Sql(database, "SELECT Value FROM Meta WHERE Key = 'SchemaVersion'");

    private static object? NewColumns(string database) =>
        Sql(database, "SELECT COUNT(*) FROM pragma_table_info('Items') WHERE name IN ('Folder', 'OutsideChoiceUtc')");

    // What is on the disk at this moment: the file and its write-ahead log (SQLite makes its third file again by itself).
    private static string CopyAsIfKilledNow(string database, string folder)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, "backup.db");
        foreach (var ending in new[] { "", "-wal" })
        {
            if (File.Exists(database + ending))
            {
                using var from = new FileStream(database + ending, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = File.Create(target + ending);
                from.CopyTo(to);
            }
        }

        return target;
    }

    [Fact]
    public async Task OldListFile_IsUpgraded_AndKeepsEveryState()
    {
        await using var kit = await KitWithEveryStateAsync();
        var before = await kit.Store.ListAsync(null, includeGone: true, CancellationToken.None);
        await MakeLayout2Async(kit);

        await kit.ReopenStoreAsync();

        Assert.Equal(8, before.Count);
        Assert.Equal(before, await kit.Store.ListAsync(null, includeGone: true, CancellationToken.None)); // state, fingerprint, upload, dates: all of it
        Assert.All(before, i => Assert.False(i.IsOutsideChoice)); // everything is in the choice until the next scan, as before
        Assert.Equal(new BackupTarget("server-1", "anna"), await kit.Store.GetTargetAsync(CancellationToken.None));
        Assert.Single(await kit.Store.ListRunsAsync(5, CancellationToken.None));
        await kit.Store.DisposeAsync();
        Assert.Equal("4", Layout(kit.DatabasePath));
        await kit.ReopenStoreAsync(); // and an upgraded list opens again
    }

    [Fact]
    public async Task ListOfLayout3_IsUpgraded_AndLosesNothing()
    {
        await using var kit = await KitWithEveryStateAsync();
        await kit.ScanAsync(BackupChoice.Everything);
        var before = await kit.Store.ListAsync(null, includeGone: true, CancellationToken.None);
        await MakeLayout3Async(kit);
        kit.Time.Advance(TimeSpan.FromDays(30));

        await kit.ReopenStoreAsync();

        Assert.Equal(before, await kit.Store.ListAsync(null, includeGone: true, CancellationToken.None));
        Assert.Equal(ByHand, Assert.Single(await kit.Store.ListRunsAsync(5, CancellationToken.None)).StartedBy);
        Assert.Equal(kit.Time.GetUtcNow(), await kit.Store.OldestWaitingAsync(CancellationToken.None)); // counted from today: no reminder at once
        await kit.Store.DisposeAsync();
        Assert.Equal("4", Layout(kit.DatabasePath));
        Assert.Equal(3L, Sql(kit.DatabasePath, "SELECT COUNT(*) FROM Items WHERE WaitingSinceUtc IS NOT NULL")); // new, hashed, uploading
        await kit.ReopenStoreAsync();
    }

    private const PhotoLibrary.Backup.Engine.RunStarter ByHand = PhotoLibrary.Backup.Engine.RunStarter.ByHand;

    [Theory]
    [InlineData(1)] // after the first new column
    [InlineData(2)] // after the second one
    [InlineData(3)] // after "waiting since" was filled in
    [InlineData(4)] // after the new layout number was written, just before the end
    public async Task AppKilledWhileLayout3IsUpgraded_TheOldListIsUntouched_AndStillOpens(int killedAtStep)
    {
        await using var kit = await KitWithEveryStateAsync();
        var before = await kit.Store.ListAsync(null, includeGone: true, CancellationToken.None);
        await MakeLayout3Async(kit);

        var killedCopy = "";
        var step = 0;
        await Assert.ThrowsAsync<TimeoutException>(() => BackupStore.OpenAsync(kit.DatabasePath, kit.Time, () =>
        {
            if (++step == killedAtStep)
            {
                killedCopy = CopyAsIfKilledNow(kit.DatabasePath, Path.Combine(Path.GetDirectoryName(kit.DatabasePath)!, "killed"));
                throw new TimeoutException("the app ends here");
            }
        }, CancellationToken.None));

        foreach (var file in new[] { kit.DatabasePath, killedCopy })
        {
            Assert.Equal("3", Layout(file));
            Assert.Equal(0L, Sql(file, "SELECT COUNT(*) FROM pragma_table_info('Items') WHERE name = 'WaitingSinceUtc'"));
            Assert.Equal(0L, Sql(file, "SELECT COUNT(*) FROM pragma_table_info('Runs') WHERE name = 'StartedBy'"));

            await using var store = await BackupStore.OpenAsync(file, kit.Time, CancellationToken.None); // the next start
            Assert.Equal(before, await store.ListAsync(null, includeGone: true, CancellationToken.None));
        }

        await kit.ReopenStoreAsync();
    }

    [Theory]
    [InlineData(1)] // after the first new column
    [InlineData(2)] // after the second one
    [InlineData(5)] // after the last step of layout 4
    [InlineData(6)] // after the new layout number was written, just before the end
    public async Task AppKilledInTheMiddleOfTheUpgrade_TheOldListIsUntouched_AndStillOpens(int killedAtStep)
    {
        await using var kit = await KitWithEveryStateAsync();
        var before = await kit.Store.ListAsync(null, includeGone: true, CancellationToken.None);
        await MakeLayout2Async(kit);

        var killedCopy = "";
        var step = 0;
        await Assert.ThrowsAsync<TimeoutException>(() => BackupStore.OpenAsync(kit.DatabasePath, kit.Time, () =>
        {
            if (++step == killedAtStep)
            {
                killedCopy = CopyAsIfKilledNow(kit.DatabasePath, Path.Combine(Path.GetDirectoryName(kit.DatabasePath)!, "killed"));
                throw new TimeoutException("the app ends here");
            }
        }, CancellationToken.None));

        // Both the file after an error and the file as a killed app leaves it: still the old layout, no half upgrade.
        foreach (var file in new[] { kit.DatabasePath, killedCopy })
        {
            Assert.Equal("2", Layout(file));
            Assert.Equal(0L, NewColumns(file));
            Assert.Equal((long)before.Count, Sql(file, "SELECT COUNT(*) FROM Items"));

            await using var store = await BackupStore.OpenAsync(file, kit.Time, CancellationToken.None); // the next start
            Assert.Equal(before, await store.ListAsync(null, includeGone: true, CancellationToken.None));
        }

        await kit.ReopenStoreAsync();
    }

    [Fact]
    public async Task NewerListFile_IsStillRefused()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        await kit.Store.DisposeAsync();
        Sql(kit.DatabasePath, "UPDATE Meta SET Value = '5' WHERE Key = 'SchemaVersion'");

        await Assert.ThrowsAsync<InvalidOperationException>(() => BackupStore.OpenAsync(kit.DatabasePath, kit.Time, CancellationToken.None));

        Assert.Equal("5", Layout(kit.DatabasePath)); // and it is not changed
        Sql(kit.DatabasePath, "UPDATE Meta SET Value = '4' WHERE Key = 'SchemaVersion'");
        await kit.ReopenStoreAsync();
    }

    [Fact]
    public async Task OtherServer_KeepsTheChoiceMarks()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile(Camera);
        kit.AddFile(WhatsApp);
        await kit.Store.BindTargetAsync(new BackupTarget("server-1", "anna"), CancellationToken.None);
        await kit.ScanAsync(BackupChoice.CameraOnly);
        var before = await kit.ItemAsync(WhatsApp);
        Assert.True(before.IsOutsideChoice);

        await kit.Store.BindTargetAsync(new BackupTarget("server-2", "anna"), CancellationToken.None);

        Assert.Equal(before, await kit.ItemAsync(WhatsApp));
        Assert.False((await kit.ItemAsync(Camera)).IsOutsideChoice);
    }

    [Fact]
    public async Task Folder_IsWrittenDown_WithTheVolume_AndFollowsTheItem()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        static PhoneItem Item(string folder) => new("external_primary/7", "a.jpg", "image/jpeg", 10, 1, null, false, Folder: folder);

        await kit.Store.ApplyScanAsync([Item("DCIM/Camera/")], BackupChoice.CameraOnly, CancellationToken.None);
        Assert.Equal("external_primary:DCIM/Camera/", (await kit.ItemAsync("external_primary/7")).Folder);

        await kit.Store.ApplyScanAsync([Item("Pictures/Holiday/")], BackupChoice.CameraOnly, CancellationToken.None);
        var moved = await kit.ItemAsync("external_primary/7");
        Assert.Equal("external_primary:Pictures/Holiday/", moved.Folder);
        Assert.True(moved.IsOutsideChoice);
        Assert.False(moved.IsGone);
    }

    [Theory]
    [InlineData("external_primary:Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/", "WhatsApp Images")]
    [InlineData("1a2b-3c4d:DCIM/Camera/", "Camera")]
    [InlineData("external_primary:Download/", "Download")]
    [InlineData("Download/", "Download")]
    [InlineData("external_primary:/", "")] // not in any folder
    [InlineData(null, "")]
    public void Album_IsTheLastFolderName(string? saved, string album) => Assert.Equal(album, PhoneFolders.Album(saved));
}
