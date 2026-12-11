namespace PhotoLibrary.Backup.Phone;

/// <summary>
/// A stream that wraps another one and can pretend the phone is slow or breaks: a wait before every read, an
/// <see cref="IOException"/> after a number of bytes, and a callback that counts the bytes. Used by <see cref="FolderPhoneMedia"/>
/// and <see cref="CountingPhoneMedia"/>.
/// </summary>
internal sealed class FakeReadStream : Stream
{
    private readonly Stream _inner;
    private readonly TimeSpan _delayPerRead;
    private readonly long? _failAfterBytes;
    private readonly Action<int>? _onRead;
    private long _bytesRead;

    public FakeReadStream(Stream inner, TimeSpan delayPerRead = default, long? failAfterBytes = null, Action<int>? onRead = null)
    {
        _inner = inner;
        _delayPerRead = delayPerRead;
        _failAfterBytes = failAfterBytes;
        _onRead = onRead;
    }

    public override bool CanRead => true;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_delayPerRead > TimeSpan.Zero)
        {
            Thread.Sleep(_delayPerRead);
        }

        var allowed = Limit(buffer.Length);
        return Finish(_inner.Read(buffer[..allowed]));
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_delayPerRead > TimeSpan.Zero)
        {
            await Task.Delay(_delayPerRead, cancellationToken);
        }

        var allowed = Limit(buffer.Length);
        return Finish(await _inner.ReadAsync(buffer[..allowed], cancellationToken));
    }

    // Reads up to the failing point first; the read AFTER it throws.
    private int Limit(int wanted)
    {
        if (_failAfterBytes is { } limit)
        {
            if (_bytesRead >= limit)
            {
                throw new IOException("The phone could not read the file (pretend error).");
            }

            return (int)Math.Min(wanted, limit - _bytesRead);
        }

        return wanted;
    }

    private int Finish(int read)
    {
        _bytesRead += read;
        if (read > 0)
        {
            _onRead?.Invoke(read);
        }

        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync();
        await base.DisposeAsync();
    }
}
