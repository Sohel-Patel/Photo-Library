namespace PhotoLibrary.UI.Connect;

/// <summary>
/// The body of a file as the phone's WebView wants it. When the page asks for a range of a video ("bytes=1000000-"), Android's
/// WebView does NOT trust the answer to be a range: it treats the stream as the WHOLE file, skips the first bytes itself and
/// reads from there (found on the phone: a 206 answer was cut a second time, so seeking gave empty or broken data). So the body
/// is shown as the whole file: <see cref="Length"/> is the file's size, and a seek ("skip") is free. The bytes really come from
/// one request to the server that starts where the page wants to read (<paramref name="bodyStart"/>); if the page reads from
/// another place (a seek that moves back, or somewhere else), a new request is made from there. Nothing is kept in memory: bytes
/// go from the network to the page.
/// </summary>
/// <param name="totalLength">Where the answer ends in the file (the file size, or the end of the asked range + 1): the page sees this as the stream's length and reads up to it.</param>
/// <param name="bodyStart">The file position where <paramref name="body"/> starts (0 for a whole file).</param>
/// <param name="body">What the server sent. Disposed with this stream.</param>
/// <param name="reopenFrom">Makes a new body that starts at the given file position. Called only when the page reads somewhere else.</param>
public sealed class FileBodyStream(
    long totalLength, long bodyStart, Stream body, Func<long, CancellationToken, Task<Stream>> reopenFrom) : Stream
{
    private Stream? _body = body;
    private long _bodyPosition = bodyStart; // the file position of the next byte of _body
    private long _position;                  // where the page is, as the page sees it
    private bool _disposed;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => totalLength;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => totalLength + offset,
        };
        _position = Math.Clamp(target, 0, totalLength);
        return _position;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty || _position >= totalLength)
        {
            return 0;
        }

        if (_body is null || _position != _bodyPosition)
        {
            _body?.Dispose();
            _body = null;
            _body = reopenFrom(_position, CancellationToken.None).GetAwaiter().GetResult();
            _bodyPosition = _position;
        }

        var read = _body.Read(buffer[..(int)Math.Min(buffer.Length, totalLength - _position)]); // never past the end of the range
        _position += read;
        _bodyPosition += read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty || _position >= totalLength)
        {
            return 0;
        }

        if (_body is null || _position != _bodyPosition)
        {
            _body?.Dispose();
            _body = null;
            _body = await reopenFrom(_position, cancellationToken);
            _bodyPosition = _position;
        }

        var read = await _body.ReadAsync(buffer[..(int)Math.Min(buffer.Length, totalLength - _position)], cancellationToken);
        _position += read;
        _bodyPosition += read;
        return read;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _body?.Dispose();
            _body = null;
        }

        base.Dispose(disposing);
    }
}
