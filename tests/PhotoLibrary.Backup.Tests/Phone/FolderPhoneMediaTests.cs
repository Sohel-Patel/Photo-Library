using System.Diagnostics;

using PhotoLibrary.Backup.Phone;

namespace PhotoLibrary.Backup.Tests.Phone;

public class FolderPhoneMediaTests
{
    private static async Task<List<PhoneItem>> ListAsync(IPhoneMedia media)
    {
        var items = new List<PhoneItem>();
        await foreach (var item in media.ListAsync(CancellationToken.None))
        {
            items.Add(item);
        }

        return items;
    }

    [Fact]
    public async Task EveryFileInTheFolder_IsOneItem_WithItsFacts()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        var when = new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.Zero);
        kit.AddFile("IMG_1.jpg", 123, when);
        kit.AddFile("clips/movie.mp4", 50, when);

        var items = await ListAsync(kit.Media);

        Assert.Equal(["IMG_1.jpg", "clips/movie.mp4"], items.Select(i => i.Id));
        var photo = items.Single(i => i.Id == "IMG_1.jpg");
        Assert.Equal("IMG_1.jpg", photo.FileName);
        Assert.Equal("image/jpeg", photo.MimeType);
        Assert.Equal(123, photo.SizeBytes);
        Assert.Equal(when.ToUnixTimeMilliseconds(), photo.ModifiedUnixMs);
        Assert.Null(photo.Generation);
        Assert.False(photo.IsPending);
        Assert.Equal("video/mp4", items.Single(i => i.Id == "clips/movie.mp4").MimeType);
    }

    [Fact]
    public async Task PendingFlag_CanBeSwitchedOnAndOff()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");

        kit.Media.SetPending("a.jpg", true);
        Assert.True((await ListAsync(kit.Media)).Single().IsPending);

        kit.Media.SetPending("a.jpg", false);
        Assert.False((await ListAsync(kit.Media)).Single().IsPending);
    }

    [Fact]
    public async Task PretendId_Name_Type_Date_AndGeneration_AreReported()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        kit.Media.SetId("a.jpg", "42");
        kit.Media.SetFileName("a.jpg", "Holiday.jpg");
        kit.Media.SetMimeType("a.jpg", "image/heic");
        kit.Media.SetModified("a.jpg", 1_234);
        kit.Media.SetGeneration("a.jpg", 99);

        var item = (await ListAsync(kit.Media)).Single();

        Assert.Equal(new PhoneItem("42", "Holiday.jpg", "image/heic", 100, 1_234, 99, false), item);
    }

    [Fact]
    public async Task AnItemWithAPretendId_CanBeOpenedByThatId()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 10);
        kit.Media.SetId("a.jpg", "42");

        await using var stream = await kit.Media.OpenReadAsync("42", 0, CancellationToken.None);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);

        Assert.Equal(BackupTestKit.BytesFor("a.jpg", 10), copy.ToArray());
    }

    [Fact]
    public async Task OpeningAtAnOffset_GivesTheRestOfTheFile()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 1000);

        await using var stream = await kit.Media.OpenReadAsync("a.jpg", 600, CancellationToken.None);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);

        Assert.Equal(BackupTestKit.BytesFor("a.jpg", 1000)[600..], copy.ToArray());
    }

    [Fact]
    public async Task ChangedFile_HasNewSizeAndALaterModifiedDate()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        var before = (await ListAsync(kit.Media)).Single();

        kit.Media.ChangeFile("a.jpg", new byte[250]);
        var after = (await ListAsync(kit.Media)).Single();

        Assert.Equal(250, after.SizeBytes);
        Assert.Equal(before.ModifiedUnixMs + 1000, after.ModifiedUnixMs);
    }

    [Fact]
    public async Task RemovedFile_IsNotListed_AndCannotBeOpened()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        kit.AddFile("b.jpg");

        kit.Media.RemoveFile("a.jpg");

        Assert.Equal(["b.jpg"], (await ListAsync(kit.Media)).Select(i => i.Id));
        await Assert.ThrowsAsync<FileNotFoundException>(() => kit.Media.OpenReadAsync("a.jpg", 0, CancellationToken.None));
    }

    [Fact]
    public async Task FailingRead_ThrowsAfterTheGivenNumberOfBytes()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 1000);
        kit.Media.FailReads("a.jpg", 300);

        await using var stream = await kit.Media.OpenReadAsync("a.jpg", 0, CancellationToken.None);
        var buffer = new byte[1000];
        var first = stream.Read(buffer, 0, 1000);

        Assert.Equal(300, first);
        Assert.Throws<IOException>(() => stream.Read(buffer, 0, 1000));
    }

    [Fact]
    public async Task SlowRead_WaitsBeforeEveryRead()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 10);
        kit.Media.SlowReads("a.jpg", TimeSpan.FromMilliseconds(150));

        await using var stream = await kit.Media.OpenReadAsync("a.jpg", 0, CancellationToken.None);
        var watch = Stopwatch.StartNew();
        stream.ReadExactly(new byte[10]);

        Assert.True(watch.ElapsedMilliseconds >= 140, $"The read took only {watch.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public async Task ReadsOriginals_CanBeSwitchedOff()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        Assert.True(kit.Media.ReadsOriginals);

        kit.Media.ReadsOriginals = false;

        Assert.False(kit.Media.ReadsOriginals);
    }

    [Theory]
    [InlineData("../outside.jpg")]
    [InlineData("..\\outside.jpg")]
    public async Task APathOutsideTheFolder_IsRefused(string path)
    {
        await using var kit = await BackupTestKit.CreateAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => kit.Media.OpenReadAsync(path, 0, CancellationToken.None));
    }

    [Fact]
    public async Task CountingPhone_RecordsWhichFilesWereReadAndHowMuch()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 300);
        kit.AddFile("b.jpg", 500);
        var counting = new CountingPhoneMedia(kit.Media);

        await using (var stream = await counting.OpenReadAsync("a.jpg", 100, CancellationToken.None))
        {
            stream.ReadExactly(new byte[200]);
        }

        Assert.Equal(["a.jpg"], counting.ItemsRead);
        Assert.Equal(200, counting.BytesRead("a.jpg"));
        Assert.Equal(0, counting.BytesRead("b.jpg"));
        Assert.Equal([("a.jpg", 100L)], counting.Opens);

        counting.Reset();
        Assert.Empty(counting.ItemsRead);
        Assert.Empty(counting.Opens);
    }
}
