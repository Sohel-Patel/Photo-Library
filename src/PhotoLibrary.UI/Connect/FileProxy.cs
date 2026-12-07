using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace PhotoLibrary.UI.Connect;

/// <summary>The answer the app hands to its page for a file request.</summary>
/// <param name="Body">The file, streamed. Disposing it also ends the request to the server.</param>
public sealed record FileProxyResponse(int StatusCode, string Reason, IReadOnlyDictionary<string, string> Headers, Stream Body);

/// <summary>
/// Fetches a file of the chosen server for the page (see <see cref="FileRequestRules"/>). The request goes through the app's
/// handler chain, so the same rules as for every other call of the app apply: the saved address (read again at every request),
/// plain http only on the home network, the "who are you?" check (<see cref="ServerTrust"/>) first, no redirects. No access
/// token is sent: the signed link is the proof, exactly as in the web app.
/// The body is STREAMED (never read into memory), also for a 300 MB video. Only the <c>Range</c> request header is sent (a video
/// seeks with it); conditional headers are not passed, because Android cannot hand a "304 Not Modified" to a page.
/// A good answer (200 or 206) is handed over as a <see cref="FileBodyStream"/>: Android's WebView skips to the start of a range
/// the partial answer for a range itself and would cut a 206 a second time.
/// </summary>
/// <param name="server">An HttpClient on the app's chain, with the placeholder base address.</param>
public sealed partial class FileProxy(HttpClient server)
{
    // Only what the page needs. Content-Length and Content-Range are left out on purpose for a good answer: see above.
    private static readonly string[] PassedHeaders = ["Content-Type", "Accept-Ranges", "ETag", "Last-Modified", "Cache-Control"];

    [GeneratedRegex(@"^bytes (\d+)-(\d+)/(\d+)$")]
    private static partial Regex ContentRange();

    /// <summary>Asks the server for the file. Never throws for a server problem: it gives an answer the page can show as "broken picture".</summary>
    public async Task<FileProxyResponse> GetAsync(string pathAndQuery, string? range, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await SendAsync(pathAndQuery, range, cancellationToken);
        }
        catch (DifferentServerException)
        {
            return Failure(HttpStatusCode.Forbidden, "Not the chosen server"); // nothing was sent to it
        }
        catch (HttpRequestException)
        {
            return Failure(HttpStatusCode.BadGateway, "Cannot reach the server");
        }

        try
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in PassedHeaders)
            {
                if (TryGetHeader(response, name, out var value))
                {
                    headers[name] = value;
                }
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent
                && TryReadPlace(response, out var start, out var end, out var total))
            {
                var body = new FileBodyStream(end, start, new ResponseStream(stream, response), (from, token) => OpenFromAsync(pathAndQuery, from, token));
                if (response.StatusCode == HttpStatusCode.PartialContent)
                {
                    // The page asked for a range: it gets the range, with its Content-Range. The length of the range is the stream's
                    // length minus where the page starts reading, so no Content-Length is passed (the WebView works it out).
                    headers["Content-Range"] = $"bytes {start.ToString(CultureInfo.InvariantCulture)}-{(end - 1).ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)}";
                    return new FileProxyResponse(206, "Partial Content", headers, body);
                }

                return new FileProxyResponse(200, "OK", headers, body);
            }

            // An error answer (404, 416, ...), or a file of unknown size: passed on as it is.
            if (TryGetHeader(response, "Content-Length", out var length))
            {
                headers["Content-Length"] = length;
            }

            var status = (int)response.StatusCode;
            var reason = string.IsNullOrWhiteSpace(response.ReasonPhrase) ? response.StatusCode.ToString() : response.ReasonPhrase;
            return new FileProxyResponse(status, reason, headers, new ResponseStream(stream, response));
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string pathAndQuery, string? range, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, pathAndQuery);
        if (!string.IsNullOrEmpty(range))
        {
            request.Headers.TryAddWithoutValidation("Range", range);
        }

        return await server.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <summary>A new body from the given file position (the page reads somewhere else than the first request started).</summary>
    private async Task<Stream> OpenFromAsync(string pathAndQuery, long from, CancellationToken cancellationToken)
    {
        var response = await SendAsync(pathAndQuery, from == 0 ? null : $"bytes={from.ToString(CultureInfo.InvariantCulture)}-", cancellationToken);
        try
        {
            if (!TryReadPlace(response, out var start, out _, out _) || start != from)
            {
                throw new IOException("The server did not send the part of the file that was asked for.");
            }

            return new ResponseStream(await response.Content.ReadAsStreamAsync(cancellationToken), response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>Where the body starts in the file and how big the whole file is, from <c>Content-Range</c> or <c>Content-Length</c>.</summary>
    private static bool TryReadPlace(HttpResponseMessage response, out long start, out long end, out long total)
    {
        start = 0;
        end = 0;
        total = 0;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var match = ContentRange().Match(response.Content.Headers.TryGetValues("Content-Range", out var values) ? string.Join("", values) : "");
            if (!match.Success)
            {
                return false;
            }

            start = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            end = long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) + 1; // the end of the range, as "up to, not including"
            total = long.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            return start < end && end <= total;
        }

        if (response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentLength is { } length)
        {
            total = length;
            end = length;
            return true;
        }

        return false;
    }

    private static FileProxyResponse Failure(HttpStatusCode status, string reason) =>
        new((int)status, reason, new Dictionary<string, string> { ["Content-Type"] = "text/plain", ["Content-Length"] = "0" }, Stream.Null);

    private static bool TryGetHeader(HttpResponseMessage response, string name, out string value)
    {
        if (name == "Content-Length" && response.Content.Headers.ContentLength is { } length)
        {
            value = length.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (response.Content.Headers.TryGetValues(name, out var values) || response.Headers.TryGetValues(name, out values))
        {
            value = string.Join(", ", values);
            return true;
        }

        value = "";
        return false;
    }

    /// <summary>The body of a response. Closing it (the page stopped reading, for example a video that jumped) ends the request.</summary>
    private sealed class ResponseStream(Stream inner, HttpResponseMessage response) : Stream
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

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => inner.Read(buffer);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);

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
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
