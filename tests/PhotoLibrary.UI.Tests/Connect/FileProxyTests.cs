using System.Net;
using System.Net.Http.Headers;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// The phone app fetches the page's pictures and videos from the server and streams them back (task 3.3b). The
/// "network" is a stub that says what the server answers.
/// </summary>
public sealed class FileProxyTests : IDisposable
{
    private const string Path = "api/v1/files/0123456789abcdef0123456789abcdef/original?u=1&exp=2&sig=abc";

    private readonly ConnectTestApp _app = new();
    private readonly List<Uri> _fileRequests = [];

    public void Dispose() => _app.Dispose();

    private async Task<FileProxy> ProxyAsync(StubHandler network, string address = ConnectTestApp.HomeAddress, Guid? serverId = null)
    {
        await _app.SaveServerAsync(address, serverId);
        return new FileProxy(_app.NewClient(new RequestNoter(_fileRequests) { InnerHandler = network }));
    }

    private static HttpResponseMessage Ok(byte[] body, string type = "image/webp") =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) { Headers = { { "Content-Type", type } } } };

    /// <summary>A server that has one file of 1,000 bytes and understands "Range: bytes=a-b" / "bytes=a-".</summary>
    private static StubHandler ServerWithAFile(List<string?>? askedRanges = null) => new(request =>
    {
        var file = Enumerable.Range(0, 1000).Select(n => (byte)(n % 251)).ToArray();
        var range = request.Headers.Range?.Ranges.SingleOrDefault();
        askedRanges?.Add(request.Headers.Range?.ToString());
        if (range is null)
        {
            return Ok(file, "video/mp4");
        }

        var from = range.From ?? 0;
        var to = Math.Min(range.To ?? 999, 999);
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(file[(int)from..((int)to + 1)]) };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, 1000);
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        response.Headers.AcceptRanges.Add("bytes");
        return response;
    });

    private static byte[] FileBytes(int from, int to) => [.. Enumerable.Range(from, to - from).Select(n => (byte)(n % 251))];

    [Fact]
    public async Task File_IsAskedFromTheChosenServer_AndGivenToThePage()
    {
        var network = new StubHandler(_ => Ok([1, 2, 3]));
        var proxy = await ProxyAsync(network);

        var answer = await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Equal(200, answer.StatusCode);
        Assert.Equal("image/webp", answer.Headers["Content-Type"]);
        Assert.Equal(3, answer.Body.Length); // the length is the stream's: the headers carry none (the WebView adds its own)
        using var body = new MemoryStream();
        await answer.Body.CopyToAsync(body);
        Assert.Equal<byte>([1, 2, 3], body.ToArray());
        Assert.Equal("http://192.168.1.20:5080/" + Path, _fileRequests.Single().AbsoluteUri); // the signature part untouched
    }

    [Fact]
    public async Task NoAccessToken_IsSentForAFile()
    {
        HttpRequestMessage? seen = null;
        var network = new StubHandler(request =>
        {
            seen = request;
            return Ok([1]);
        });
        var proxy = await ProxyAsync(network);
        await _app.LoginAsync(); // there IS a login on the phone

        await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Null(seen!.Headers.Authorization); // the signed link is the proof, as in the web app
    }

    [Fact]
    public async Task RangeRequest_Gives206WithItsRange_AndTheRightBytes()
    {
        var asked = new List<string?>();
        var proxy = await ProxyAsync(ServerWithAFile(asked));

        var answer = await proxy.GetAsync(Path, "bytes=100-199", CancellationToken.None);

        Assert.Equal("bytes=100-199", asked.Single());
        Assert.Equal(206, answer.StatusCode);
        Assert.Equal("bytes 100-199/1000", answer.Headers["Content-Range"]);
        Assert.Equal("video/mp4", answer.Headers["Content-Type"]);
        Assert.False(answer.Headers.ContainsKey("Content-Length"));
        Assert.Equal(200, answer.Body.Length); // as the WebView sees it: the whole file up to the end of the range
        answer.Body.Seek(100, SeekOrigin.Begin); // the WebView skips to the start of the range itself
        var bytes = new byte[100];
        answer.Body.ReadExactly(bytes);
        Assert.Equal(FileBytes(100, 200), bytes);
        Assert.Single(asked); // the skip did not ask the server again
    }

    [Fact]
    public async Task OpenEndedRange_GivesEverythingFromThere()
    {
        var proxy = await ProxyAsync(ServerWithAFile());

        var answer = await proxy.GetAsync(Path, "bytes=900-", CancellationToken.None);

        Assert.Equal(206, answer.StatusCode);
        Assert.Equal("bytes 900-999/1000", answer.Headers["Content-Range"]);
        answer.Body.Seek(900, SeekOrigin.Begin);
        using var rest = new MemoryStream();
        await answer.Body.CopyToAsync(rest);
        Assert.Equal(FileBytes(900, 1000), rest.ToArray());
    }

    [Fact]
    public async Task ReadingSomewhereElse_AsksTheServerForThatPart()
    {
        var asked = new List<string?>();
        var proxy = await ProxyAsync(ServerWithAFile(asked));
        var answer = await proxy.GetAsync(Path, "bytes=100-199", CancellationToken.None);

        answer.Body.Seek(150, SeekOrigin.Begin); // not where the first body starts
        var bytes = new byte[10];
        answer.Body.ReadExactly(bytes);

        Assert.Equal(FileBytes(150, 160), bytes);
        Assert.Equal(["bytes=100-199", "bytes=150-"], asked);
    }

    [Fact]
    public async Task BigFile_IsStreamed_NotReadIntoMemory()
    {
        var source = new EndlessStream(300L * 1024 * 1024);
        var network = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(source) { Headers = { ContentLength = 300L * 1024 * 1024 } },
        });
        var proxy = await ProxyAsync(network);

        var answer = await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Equal(300L * 1024 * 1024, answer.Body.Length);
        Assert.Equal(0, source.BytesRead); // the answer is ready before a single byte of the file was read
        var buffer = new byte[1024 * 1024];
        await answer.Body.ReadExactlyAsync(buffer);
        Assert.True(source.BytesRead < 8 * 1024 * 1024, $"read {source.BytesRead} bytes for a 1 MB page request"); // nowhere near 300 MB
    }

    [Fact]
    public async Task FileOfUnknownSize_IsStillStreamed_AsItIs()
    {
        var source = new EndlessStream(10_000);
        var network = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(source) }); // no length
        var proxy = await ProxyAsync(network);

        var answer = await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Equal(200, answer.StatusCode);
        Assert.False(answer.Body.CanSeek);
        Assert.Equal(0, source.BytesRead);
    }

    [Fact]
    public async Task ClosingTheBody_EndsTheRequest()
    {
        var source = new EndlessStream(1024 * 1024);
        var network = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(source) { Headers = { ContentLength = 1024 * 1024 } },
        });
        var proxy = await ProxyAsync(network);
        var answer = await proxy.GetAsync(Path, null, CancellationToken.None);

        await answer.Body.DisposeAsync(); // the video jumped: the page stopped reading

        Assert.True(source.Disposed);
    }

    [Fact]
    public async Task ServerAnswerNotFound_IsPassedOn()
    {
        var network = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var proxy = await ProxyAsync(network);

        var answer = await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Equal(404, answer.StatusCode);
        Assert.Equal(0, await answer.Body.ReadAsync(new byte[10]));
    }

    [Fact]
    public async Task RangeNotSatisfiable_IsPassedOn()
    {
        var network = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
        var proxy = await ProxyAsync(network);

        var answer = await proxy.GetAsync(Path, "bytes=9000-", CancellationToken.None);

        Assert.Equal(416, answer.StatusCode);
    }

    [Fact]
    public async Task ServerThatCannotBeReached_GivesBadGateway()
    {
        var network = new StubHandler(_ => throw new HttpRequestException("no route"));
        var proxy = await ProxyAsync(network);

        var answer = await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Equal(502, answer.StatusCode);
    }

    [Fact]
    public async Task DifferentServerAtTheSavedAddress_GetsNoFileRequest()
    {
        var network = new StubHandler(_ => Ok([1]));
        var proxy = await ProxyAsync(network, serverId: ConnectTestApp.OtherServerId); // the pretend server has another id

        var answer = await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Equal(403, answer.StatusCode);
        Assert.Equal(0, network.Calls);
    }

    [Fact]
    public async Task PlainHttpToAnInternetAddress_IsNotSent()
    {
        var network = new StubHandler(_ => Ok([1]));
        var proxy = await ProxyAsync(network, "http://203.0.113.5:5080/");

        var answer = await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Equal(502, answer.StatusCode);
        Assert.Equal(0, network.Calls);
    }

    [Fact]
    public async Task NoServerChosen_IsNotSent()
    {
        var network = new StubHandler(_ => Ok([1]));
        var proxy = new FileProxy(_app.NewClient(network));

        var answer = await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Equal(502, answer.StatusCode);
        Assert.Equal(0, network.Calls);
    }

    [Fact]
    public async Task ChangedAddress_IsUsedByTheNextFile()
    {
        var network = new StubHandler(_ => Ok([1]));
        var proxy = await ProxyAsync(network);
        await proxy.GetAsync(Path, null, CancellationToken.None);

        await _app.SaveServerAsync("http://192.168.1.77:5090/"); // the router gave the server a new address
        await proxy.GetAsync(Path, null, CancellationToken.None);

        Assert.Equal("http://192.168.1.77:5090/" + Path, _fileRequests.Last().AbsoluteUri);
    }

    /// <summary>A file that makes up its bytes as they are read, and remembers how many were read.</summary>
    private sealed class EndlessStream(long length) : Stream
    {
        public long BytesRead { get; private set; }

        public bool Disposed { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => BytesRead;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = (int)Math.Min(buffer.Length, length - BytesRead);
            buffer[..count].Clear();
            BytesRead += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}

/// <summary>Writes down the address of every request that passes, then hands it on.</summary>
internal sealed class RequestNoter(List<Uri> uris) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        uris.Add(request.RequestUri!);
        return base.SendAsync(request, cancellationToken);
    }
}
