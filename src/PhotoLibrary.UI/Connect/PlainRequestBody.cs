using System.Net;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// The body of an answer that comes over plain HTTP (task 5.4d, found in the attacker review). A big photo or video is still on its way long after
/// the answer began. Its request counts as "running" until the body was read to its end or closed, so the app does not move to the encrypted address
/// in the middle of it. When the app moves at once (<see cref="ServerConnection.SaveAsync"/>), the rest of the body is cut.
/// </summary>
internal sealed class PlainRequestBody : HttpContent
{
    private readonly HttpContent _inner;
    private readonly PlainRequest _request;

    private PlainRequestBody(HttpContent inner, PlainRequest request)
    {
        _inner = inner;
        _request = request;
        foreach (var (name, values) in inner.Headers)
        {
            Headers.TryAddWithoutValidation(name, values);
        }
    }

    /// <summary>From now on <paramref name="request"/> ends with the body of the answer.</summary>
    public static void Watch(HttpResponseMessage response, PlainRequest request)
    {
        if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
        {
            request.Dispose(); // nothing follows
            return;
        }

        var body = new PlainRequestBody(response.Content, request);
        response.Content = body;
        // Not on this thread: closing a body that was not read to its end can block on Android.
        request.WhenCut(() => _ = Task.Run(body.Dispose));
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _inner.Headers.ContentLength ?? 0;
        return _inner.Headers.ContentLength is not null;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        await using var body = await CreateContentReadStreamAsync(cancellationToken);
        await body.CopyToAsync(stream, cancellationToken);
    }

    protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

    protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
        new CountedStream(await _inner.ReadAsStreamAsync(cancellationToken), _request);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                _inner.Dispose();
            }
            finally
            {
                _request.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    private sealed class CountedStream(Stream inner, PlainRequest request) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            request.ThrowIfCut();
            return Noted(inner.Read(buffer), buffer.Length);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            request.ThrowIfCut();
            return Noted(await inner.ReadAsync(buffer, cancellationToken), buffer.Length);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    inner.Dispose();
                }
                finally
                {
                    request.Dispose();
                }
            }

            base.Dispose(disposing);
        }

        private int Noted(int read, int asked)
        {
            request.ThrowIfCut(); // bytes that came after the cut are not used
            if (read == 0 && asked > 0)
            {
                request.Dispose(); // the end
            }

            return read;
        }
    }
}
