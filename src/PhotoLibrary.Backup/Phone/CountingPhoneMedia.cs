using System.Collections.Concurrent;

namespace PhotoLibrary.Backup.Phone;

/// <summary>
/// Wraps a phone and records which files were opened and how many bytes were read from each, for tests and checks
/// ("the second run reads no file at all").
/// </summary>
public sealed class CountingPhoneMedia : IPhoneMedia
{
    private readonly IPhoneMedia _inner;
    private readonly ConcurrentDictionary<string, long> _bytesById = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(string ItemId, long FromOffset)> _opens = new();
    private int _listCalls;

    public CountingPhoneMedia(IPhoneMedia inner) => _inner = inner;

    public bool ReadsOriginals => _inner.ReadsOriginals;

    /// <summary>How many times the list was asked for.</summary>
    public int ListCalls => Volatile.Read(ref _listCalls);

    /// <summary>Every open, in order: the item and the offset it was opened at.</summary>
    public IReadOnlyList<(string ItemId, long FromOffset)> Opens => [.. _opens];

    /// <summary>Items that had at least one byte read.</summary>
    public IReadOnlyCollection<string> ItemsRead => [.. _bytesById.Where(p => p.Value > 0).Select(p => p.Key)];

    /// <summary>Bytes read from one item (0 when never read).</summary>
    public long BytesRead(string itemId) => _bytesById.TryGetValue(itemId, out var bytes) ? bytes : 0;

    public long TotalBytesRead => _bytesById.Values.Sum();

    /// <summary>Forgets everything counted so far (the next run is counted from zero).</summary>
    public void Reset()
    {
        _bytesById.Clear();
        _opens.Clear();
        Interlocked.Exchange(ref _listCalls, 0);
    }

    public IAsyncEnumerable<PhoneItem> ListAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _listCalls);
        return _inner.ListAsync(cancellationToken);
    }

    public async Task<Stream> OpenReadAsync(string itemId, long fromOffset, CancellationToken cancellationToken)
    {
        var stream = await _inner.OpenReadAsync(itemId, fromOffset, cancellationToken);
        _opens.Enqueue((itemId, fromOffset));
        return new FakeReadStream(stream, onRead: n => _bytesById.AddOrUpdate(itemId, n, (_, old) => old + n));
    }
}
