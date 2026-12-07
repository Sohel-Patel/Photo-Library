using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// The body of a file as the phone's WebView reads it: it looks like the whole file (up to the end of the asked range), skipping is
/// free, and the bytes come from one request that starts where the page reads.
/// </summary>
public class FileBodyStreamTests
{
    // A "file" of 1,000 bytes where byte number n has the value n % 251, so a test can tell WHICH bytes it got.
    private static byte[] Bytes(long from, long to) => [.. Enumerable.Range((int)from, (int)(to - from)).Select(n => (byte)(n % 251))];

    private sealed class Reopens
    {
        public List<long> From { get; } = [];

        public List<TrackedStream> Streams { get; } = [];

        public Task<Stream> Open(long from, CancellationToken token)
        {
            From.Add(from);
            var stream = new TrackedStream(Bytes(from, 1000));
            Streams.Add(stream);
            return Task.FromResult<Stream>(stream);
        }
    }

    private sealed class TrackedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public bool Closed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }

    private static (FileBodyStream Stream, Reopens Reopens, TrackedStream First) RangeBody(long start, long endExclusive)
    {
        var reopens = new Reopens();
        var first = new TrackedStream(Bytes(start, endExclusive));
        return (new FileBodyStream(endExclusive, start, first, reopens.Open), reopens, first);
    }

    [Fact]
    public void Length_IsWhereTheAnswerEnds_AndTheStartIsPositionZero()
    {
        var (stream, _, _) = RangeBody(100, 200);

        Assert.Equal(200, stream.Length);
        Assert.Equal(0, stream.Position);
        Assert.True(stream.CanSeek);
    }

    [Fact]
    public void SkippingToTheStartOfTheRange_ThenReading_GivesTheRange()
    {
        var (stream, reopens, _) = RangeBody(100, 200);

        stream.Seek(100, SeekOrigin.Current); // what the WebView does first
        var buffer = new byte[100];
        stream.ReadExactly(buffer);

        Assert.Equal(Bytes(100, 200), buffer);
        Assert.Empty(reopens.From); // no new request: the skip cost nothing
    }

    [Fact]
    public void Reading_NeverGoesPastTheEndOfTheRange()
    {
        var first = new TrackedStream(Bytes(100, 1000)); // the server sent more than the page asked for
        var stream = new FileBodyStream(200, 100, first, new Reopens().Open);
        stream.Seek(100, SeekOrigin.Begin);

        var buffer = new byte[2048];
        var read = stream.Read(buffer, 0, buffer.Length);

        Assert.Equal(100, read);
        Assert.Equal(0, stream.Read(buffer, 0, buffer.Length)); // the end
    }

    [Fact]
    public void ReadingFromAnotherPlace_OpensANewBodyThere()
    {
        var (stream, reopens, first) = RangeBody(100, 200);
        stream.Seek(100, SeekOrigin.Begin);
        stream.ReadExactly(new byte[10]);

        stream.Seek(150, SeekOrigin.Begin); // a jump inside the range, away from where the body is
        var buffer = new byte[5];
        stream.ReadExactly(buffer);

        Assert.Equal([150L], reopens.From);
        Assert.Equal(Bytes(150, 155), buffer);
        Assert.True(first.Closed); // the old body is closed
    }

    [Fact]
    public async Task ReadAsync_WorksLikeRead()
    {
        var (stream, reopens, _) = RangeBody(100, 200);
        stream.Seek(100, SeekOrigin.Begin);
        var buffer = new byte[4096];

        var read = await stream.ReadAsync(buffer);
        stream.Seek(120, SeekOrigin.Begin);
        var again = await stream.ReadAsync(buffer.AsMemory(0, 10));

        Assert.Equal(100, read);
        Assert.Equal(10, again);
        Assert.Equal([120L], reopens.From);
    }

    [Fact]
    public void WholeFile_StartsAtZero_AndReadsToTheEnd()
    {
        var (stream, reopens, _) = RangeBody(0, 1000);

        using var all = new MemoryStream();
        stream.CopyTo(all);

        Assert.Equal(Bytes(0, 1000), all.ToArray());
        Assert.Empty(reopens.From);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(5000, 200)]
    public void SeekingOutsideTheFile_StaysInsideIt(long wanted, long expected)
    {
        var (stream, _, _) = RangeBody(100, 200);

        Assert.Equal(expected, stream.Seek(wanted, SeekOrigin.Begin));
    }

    [Fact]
    public void Closing_ClosesTheBody_AndALaterBodyToo()
    {
        var (stream, reopens, first) = RangeBody(100, 200);
        stream.Seek(100, SeekOrigin.Begin);
        stream.ReadExactly(new byte[1]);
        stream.Seek(150, SeekOrigin.Begin);
        stream.ReadExactly(new byte[1]);

        stream.Dispose();

        Assert.True(first.Closed);
        Assert.True(reopens.Streams.Single().Closed);
    }

    [Fact]
    public void Writing_IsNotAllowed()
    {
        var (stream, _, _) = RangeBody(0, 10);

        Assert.False(stream.CanWrite);
        Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
    }
}
