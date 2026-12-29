using System.Security.Cryptography;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Fingerprints;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests.Fingerprints;

[Collection(MemoryMeasuredCollection.Name)]
public class FingerprinterTests
{
    private const int Megabyte = 1024 * 1024;

    private static async Task<IReadOnlyList<BackupItemInfo>> ItemsToHashAsync(BackupTestKit kit) =>
        await kit.Store.ListAsync(BackupItemState.New, false, CancellationToken.None);

    private static async Task ScanListAsync(BackupTestKit kit, IPhoneMedia media)
    {
        await PhoneScanner.ScanAsync(media, kit.Store, BackupChoice.Everything, CancellationToken.None);
    }

    [Fact]
    public async Task Fingerprint_IsTheSha256OfTheFile_AndTheItemIsHashed()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 2_500_000); // two and a half chunks
        await kit.ScanAsync();
        using var fingerprinter = new Fingerprinter(kit.Media, kit.Store);

        var results = await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), CancellationToken.None);

        var expected = Convert.ToHexStringLower(SHA256.HashData(BackupTestKit.BytesFor("a.jpg", 2_500_000)));
        var result = Assert.Single(results);
        Assert.Equal(FingerprintOutcome.Computed, result.Outcome);
        Assert.Equal(expected, result.Sha256);
        Assert.Equal(2_500_000, result.BytesRead);

        var item = await kit.ItemAsync("a.jpg");
        Assert.Equal(expected, item.Sha256);
        Assert.Equal(BackupItemState.Hashed, item.State);
        Assert.True(item.HasValidFingerprint);
    }

    [Fact]
    public async Task EmptyFile_HasTheFingerprintOfNothing()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("empty.jpg", 0);
        await kit.ScanAsync();

        await kit.HashAllAsync();

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData([])), (await kit.ItemAsync("empty.jpg")).Sha256);
    }

    [Fact]
    public async Task SameBytesUnderTwoNames_HaveTheSameFingerprint()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("camera/IMG_1.jpg", 300);
        File.Copy(Path.Combine(kit.PhoneFolder, "camera", "IMG_1.jpg"), Path.Combine(kit.PhoneFolder, "IMG_1-whatsapp.jpg"));
        await kit.ScanAsync();

        await kit.HashAllAsync();

        Assert.Equal((await kit.ItemAsync("camera/IMG_1.jpg")).Sha256, (await kit.ItemAsync("IMG_1-whatsapp.jpg")).Sha256);
    }

    [Fact]
    public async Task SecondRun_ReadsNoFileAtAll()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 5000);
        kit.AddFile("b.jpg", 7000);
        var counting = new CountingPhoneMedia(kit.Media);
        await ScanListAsync(kit, counting);
        using var fingerprinter = new Fingerprinter(counting, kit.Store);

        await fingerprinter.FingerprintAsync(await kit.Store.ListAsync(null, false, CancellationToken.None), CancellationToken.None);
        Assert.Equal(12_000, counting.TotalBytesRead);

        counting.Reset();
        await ScanListAsync(kit, counting);
        var second = await fingerprinter.FingerprintAsync(await kit.Store.ListAsync(null, false, CancellationToken.None), CancellationToken.None);

        Assert.All(second, r => Assert.Equal(FingerprintOutcome.AlreadyKnown, r.Outcome));
        Assert.Empty(counting.ItemsRead);
        Assert.Empty(counting.Opens);
        Assert.Equal(0, counting.TotalBytesRead);
    }

    [Fact]
    public async Task ChangedFile_IsReadAgain_AndGetsANewFingerprint()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 5000);
        await kit.ScanAsync();
        await kit.HashAllAsync();
        var first = (await kit.ItemAsync("a.jpg")).Sha256;

        kit.Media.ChangeFile("a.jpg", new byte[6000]);
        await kit.ScanAsync();
        var counting = new CountingPhoneMedia(kit.Media);
        using var fingerprinter = new Fingerprinter(counting, kit.Store);
        await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), CancellationToken.None);

        Assert.Equal(6000, counting.BytesRead("a.jpg"));
        var item = await kit.ItemAsync("a.jpg");
        Assert.NotEqual(first, item.Sha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(new byte[6000])), item.Sha256);
    }

    [Fact]
    public async Task NewGenerationOfTheSameBytes_MakesTheItemNewAgain()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 100);
        kit.Media.SetGeneration("a.jpg", 1);
        await kit.ScanAsync();
        await kit.HashAllAsync();

        kit.Media.SetGeneration("a.jpg", 2); // the phone says "modified"
        await kit.ScanAsync();

        Assert.Equal(BackupItemState.New, (await kit.ItemAsync("a.jpg")).State);
    }

    [Fact]
    public async Task BigFile_IsReadInPiecesOfAtMostOneMegabyte()
    {
        var media = new GeneratedMedia().Add("big", (5L * Megabyte) + 123);
        await using var kit = await BackupTestKit.CreateAsync();
        await ScanListAsync(kit, media);
        using var fingerprinter = new Fingerprinter(media, kit.Store);

        await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), CancellationToken.None);

        Assert.True(media.ReadRequests.Count >= 6, $"Only {media.ReadRequests.Count} reads for a file of 5 MB and a bit.");
        Assert.All(media.ReadRequests, size => Assert.True(size <= Megabyte, $"A read of {size} bytes is more than 1 MB."));
        Assert.Equal((5L * Megabyte) + 123, media.TotalServed);
    }

    [Fact]
    public async Task BigVideo_IsReadInChunks_AndNeverHeldInMemory()
    {
        // A pretend 400 MB video made of zeros. If the whole file were held in memory the growth below would be 400 MB; the real 4 GB file is tried on the phone (check 3.7).
        var media = new GeneratedMedia().Add("huge", 400L * Megabyte);
        await using var kit = await BackupTestKit.CreateAsync();
        await ScanListAsync(kit, media);
        var memoryBefore = GC.GetTotalMemory(forceFullCollection: true);
        using var fingerprinter = new Fingerprinter(media, kit.Store);

        var results = await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), CancellationToken.None);

        Assert.Equal(FingerprintOutcome.Computed, results.Single().Outcome);
        Assert.Equal(400L * Megabyte, media.TotalServed);
        Assert.All(media.ReadRequests, size => Assert.True(size <= Megabyte));
        var growth = GC.GetTotalMemory(forceFullCollection: true) - memoryBefore;
        Assert.True(growth < 8L * Megabyte, $"The managed memory grew by {growth / Megabyte} MB.");
    }

    [Fact]
    public async Task Stop_IsNoticedWithinOneChunk_AndNothingIsSaved()
    {
        var media = new GeneratedMedia().Add("big", 50L * Megabyte);
        await using var kit = await BackupTestKit.CreateAsync();
        await ScanListAsync(kit, media);
        using var cancel = new CancellationTokenSource();
        media.OnBytesServed = served =>
        {
            if (served >= 2L * Megabyte)
            {
                cancel.Cancel(); // the person taps Stop while the second chunk is read
            }
        };
        using var fingerprinter = new Fingerprinter(media, kit.Store);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), cancel.Token));

        Assert.True(media.TotalServed <= 3L * Megabyte, $"{media.TotalServed / Megabyte} MB were read after Stop.");
        var item = await kit.ItemAsync("big");
        Assert.Equal(BackupItemState.New, item.State);
        Assert.Null(item.Sha256);
    }

    [Fact]
    public async Task StopBeforeTheStart_ReadsNothing()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 5000);
        await kit.ScanAsync();
        var counting = new CountingPhoneMedia(kit.Media);
        using var fingerprinter = new Fingerprinter(counting, kit.Store);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), cancel.Token));

        Assert.Equal(0, counting.TotalBytesRead);
    }

    [Fact]
    public async Task ReadingHappensOnTheFingerprintThread_NotOnTheCallersThread()
    {
        var media = new GeneratedMedia().Add("a", 3L * Megabyte);
        await using var kit = await BackupTestKit.CreateAsync();
        await ScanListAsync(kit, media);
        using var thread = new FingerprintThread();
        using var fingerprinter = new Fingerprinter(media, kit.Store, new FingerprintOptions { Thread = thread });

        await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), CancellationToken.None);

        Assert.NotEmpty(media.ReadThreads);
        Assert.All(media.ReadThreads, id => Assert.Equal(thread.ThreadId, id));
        Assert.NotEqual(Environment.CurrentManagedThreadId, thread.ThreadId);
    }

    [Fact]
    public async Task TwoFilesAskedAtTheSameTime_AreReadOneAfterTheOther_OnOneThread()
    {
        var media = new GeneratedMedia().Add("a", 3L * Megabyte).Add("b", 3L * Megabyte);
        await using var kit = await BackupTestKit.CreateAsync();
        await ScanListAsync(kit, media);
        var items = await ItemsToHashAsync(kit);
        using var fingerprinter = new Fingerprinter(media, kit.Store);

        var both = await Task.WhenAll(items.Select(i => fingerprinter.FingerprintAsync(i, CancellationToken.None)));

        Assert.All(both, r => Assert.Equal(FingerprintOutcome.Computed, r.Outcome));
        Assert.Single(media.ReadThreads.Distinct());
    }

    [Fact]
    public async Task EveryChunk_ReportsTheBytesSoFar_OnTheFingerprintThread()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 2_500_000);
        await kit.ScanAsync();
        var totals = new List<long>();
        var threads = new List<int>();
        using var thread = new FingerprintThread();
        using var fingerprinter = new Fingerprinter(kit.Media, kit.Store, new FingerprintOptions
        {
            Thread = thread,
            AfterEachChunk = (bytes, _) =>
            {
                totals.Add(bytes);
                threads.Add(Environment.CurrentManagedThreadId);
            },
        });

        await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), CancellationToken.None);

        Assert.True(totals.Count >= 3);
        Assert.Equal(totals.Order(), totals);
        Assert.Equal(2_500_000, totals[^1]);
        Assert.All(threads, id => Assert.Equal(thread.ThreadId, id));
    }

    [Fact]
    public async Task FileThatChangedWhileItWasRead_IsNotSaved()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 1000);
        await kit.ScanAsync();
        // The list says 1000 bytes, but when we read, the file is already longer.
        File.WriteAllBytes(Path.Combine(kit.PhoneFolder, "a.jpg"), new byte[1500]);
        using var fingerprinter = new Fingerprinter(kit.Media, kit.Store);

        var result = (await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), CancellationToken.None)).Single();

        Assert.Equal(FingerprintOutcome.FileChanged, result.Outcome);
        Assert.Null((await kit.ItemAsync("a.jpg")).Sha256);
    }

    [Fact]
    public async Task FileThatIsGone_IsReportedGone_AndNothingIsSaved()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg");
        await kit.ScanAsync();
        kit.Media.RemoveFile("a.jpg");
        using var fingerprinter = new Fingerprinter(kit.Media, kit.Store);

        var result = (await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), CancellationToken.None)).Single();

        Assert.Equal(FingerprintOutcome.Gone, result.Outcome);
        Assert.Equal(BackupItemState.New, (await kit.ItemAsync("a.jpg")).State);
    }

    [Fact]
    public async Task ReadError_IsWrittenDownInPlainWords_AndTheItemStaysNew()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("a.jpg", 5000);
        kit.Media.FailReads("a.jpg", 100);
        await kit.ScanAsync();
        using var fingerprinter = new Fingerprinter(kit.Media, kit.Store);

        var result = (await fingerprinter.FingerprintAsync(await ItemsToHashAsync(kit), CancellationToken.None)).Single();

        Assert.Equal(FingerprintOutcome.Unreadable, result.Outcome);
        var item = await kit.ItemAsync("a.jpg");
        Assert.Equal(BackupItemState.New, item.State);
        Assert.Contains("would not give the file", item.LastProblem);
    }

    [Fact]
    public async Task TooBigItem_IsNeverRead()
    {
        await using var kit = await BackupTestKit.CreateAsync();
        kit.AddFile("big.mp4", 5000);
        await kit.ScanAsync();
        await kit.Store.MarkTooBigAsync("big.mp4", CancellationToken.None);
        var counting = new CountingPhoneMedia(kit.Media);
        using var fingerprinter = new Fingerprinter(counting, kit.Store);

        var result = await fingerprinter.FingerprintAsync(await kit.ItemAsync("big.mp4"), CancellationToken.None);

        Assert.Equal(FingerprintOutcome.Skipped, result.Outcome);
        Assert.Empty(counting.Opens);
    }
}
