using System.Buffers;
using System.Net;

namespace PhotoLibrary.Backup.Remote;

/// <summary>
/// The body of one PATCH: <c>count</c> bytes read from the phone's file and written straight to the network in small pieces (64 KB).
/// Nothing the size of a piece is ever in memory. After every write it tells the watchdog "there was progress". If the PHONE'S file
/// fails while reading, the exception is kept in <see cref="SourceError"/> (the HTTP stack wraps it, so the caller cannot tell it
/// from a network failure otherwise).
/// </summary>
internal sealed class ProgressContent : HttpContent
{
    private const int BufferSize = 64 * 1024;

    private readonly Stream _source;
    private readonly long _count;
    private readonly Action<int> _written;

    public ProgressContent(Stream source, long count, Action<int> written)
    {
        _source = source;
        _count = count;
        _written = written;
        Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/offset+octet-stream");
    }

    /// <summary>Set when reading the phone's file failed, or it ended before <c>count</c> bytes.</summary>
    public Exception? SourceError { get; private set; }

    protected override bool TryComputeLength(out long length)
    {
        length = _count;
        return true;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long remaining = _count;
            while (remaining > 0)
            {
                int read;
                try
                {
                    read = await _source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken);
                    if (read == 0)
                    {
                        throw new EndOfStreamException("The file on the phone ended before all its bytes were read.");
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
                {
                    SourceError = exception;
                    throw;
                }

                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                remaining -= read;
                _written(read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
