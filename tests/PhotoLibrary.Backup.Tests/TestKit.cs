using Microsoft.Extensions.Time.Testing;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Fingerprints;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Tests;

/// <summary>A new empty folder in the temp folder, deleted at the end of the test.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PhotoLibrary.Backup.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not a failed test.
        }
    }
}

/// <summary>
/// What most tests need: a pretend phone (a folder of files), a backup list (a SQLite file) and a clock the test controls.
/// Use it with <c>await using var kit = await BackupTestKit.CreateAsync();</c>.
/// </summary>
internal sealed class BackupTestKit : IAsyncDisposable
{
    private readonly TempFolder _folder;
    private int _fileCounter;

    private BackupTestKit(TempFolder folder, FakeTimeProvider time, BackupStore store)
    {
        _folder = folder;
        Time = time;
        Store = store;
        Media = new FolderPhoneMedia(PhoneFolder);
    }

    public FakeTimeProvider Time { get; }

    public string PhoneFolder => System.IO.Path.Combine(_folder.Path, "phone");

    public string DatabasePath => System.IO.Path.Combine(_folder.Path, "app", "backup.db");

    public FolderPhoneMedia Media { get; }

    public BackupStore Store { get; private set; }

    public static async Task<BackupTestKit> CreateAsync()
    {
        var folder = new TempFolder();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero));
        var store = await BackupStore.OpenAsync(System.IO.Path.Combine(folder.Path, "app", "backup.db"), time, CancellationToken.None);
        return new BackupTestKit(folder, time, store);
    }

    /// <summary>Makes (or overwrites) a file on the pretend phone. The bytes depend on the name and size, so two names give two different pictures.</summary>
    public string AddFile(string path, int size = 100, DateTimeOffset? modified = null)
    {
        var full = System.IO.Path.Combine(PhoneFolder, path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, BytesFor(path, size));

        // Every new file is one minute newer than the one before, so "newest first" has a clear answer.
        var when = modified ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(++_fileCounter);
        File.SetLastWriteTimeUtc(full, when.UtcDateTime);
        return path;
    }

    public static byte[] BytesFor(string name, int size)
    {
        var seed = name.Aggregate(17, (sum, c) => unchecked((sum * 31) + c));
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    public Task<ScanResult> ScanAsync(BackupChoice choice = BackupChoice.Everything) => PhoneScanner.ScanAsync(Media, Store, choice, CancellationToken.None);

    public async Task<BackupItemInfo> ItemAsync(string id)
    {
        return await Store.GetAsync(id, CancellationToken.None) ?? throw new InvalidOperationException($"No row for {id}");
    }

    /// <summary>Fingerprints every item that has no valid fingerprint yet (what the engine does before it asks the server).</summary>
    public async Task HashAllAsync()
    {
        using var fingerprinter = new Fingerprinter(Media, Store);
        await fingerprinter.FingerprintAsync(await Store.ListAsync(BackupItemState.New, includeGone: false, CancellationToken.None), CancellationToken.None);
    }

    /// <summary>Closes the list and opens the same file again (what an app restart does).</summary>
    public async Task ReopenStoreAsync()
    {
        await Store.DisposeAsync();
        Store = await BackupStore.OpenAsync(DatabasePath, Time, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await Store.DisposeAsync();
        _folder.Dispose();
    }
}

/// <summary>
/// A pretend phone with no files at all: every item is made of zeros and exists only in memory. For big "files" and for
/// watching exactly how the bytes are asked for.
/// </summary>
internal sealed class GeneratedMedia : IPhoneMedia
{
    private readonly Dictionary<string, long> _sizes = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public bool ReadsOriginals => true;

    /// <summary>Called after every read with the total number of bytes handed out so far (all items together).</summary>
    public Action<long>? OnBytesServed { get; set; }

    /// <summary>The size of every read that was asked for, in order.</summary>
    public List<int> ReadRequests { get; } = [];

    /// <summary>The managed thread id that did each read.</summary>
    public List<int> ReadThreads { get; } = [];

    public long TotalServed { get; private set; }

    public GeneratedMedia Add(string id, long size)
    {
        _sizes[id] = size;
        return this;
    }

    public async IAsyncEnumerable<PhoneItem> ListAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (var (id, size) in _sizes)
        {
            yield return new PhoneItem(id, id + ".mp4", "video/mp4", size, 1_700_000_000_000, null, false);
        }
    }

    public Task<Stream> OpenReadAsync(string itemId, long fromOffset, CancellationToken cancellationToken)
    {
        return Task.FromResult<Stream>(new ZeroStream(this, _sizes[itemId], fromOffset));
    }

    private sealed class ZeroStream(GeneratedMedia owner, long length, long start) : Stream
    {
        private long _position = start;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - _position);
            Array.Clear(buffer, offset, n);
            _position += n;
            lock (owner._lock)
            {
                owner.ReadRequests.Add(count);
                owner.ReadThreads.Add(Environment.CurrentManagedThreadId);
                owner.TotalServed += n;
            }

            owner.OnBytesServed?.Invoke(owner.TotalServed);
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
