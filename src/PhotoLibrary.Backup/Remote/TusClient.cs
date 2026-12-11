using System.Globalization;
using System.Net;
using System.Text;

namespace PhotoLibrary.Backup.Remote;

/// <summary>What the server must be told when an upload starts.</summary>
/// <param name="Length">The size of the file in bytes.</param>
/// <param name="FileName">The phone's file name (the server only keeps it as text; it never builds a folder from it).</param>
/// <param name="Sha256">The fingerprint, 64 lower-case hex characters.</param>
/// <param name="LastModifiedMs">The file's modified date in Unix milliseconds. Optional.</param>
public sealed record TusNewUpload(long Length, string FileName, string Sha256, long? LastModifiedMs);

/// <summary>What the server knows about a half upload (the answer to HEAD).</summary>
/// <param name="Offset">How many bytes it has. The next byte to send is this one.</param>
/// <param name="Length">The size the upload was started with, when the server says it.</param>
public sealed record TusOffset(long Offset, long? Length);

/// <summary>How one <see cref="TusClient.SendAsync"/> ended.</summary>
public sealed class TusSendResult : ServerResult
{
    /// <summary>
    /// The last offset the SERVER confirmed (what it answered to a piece), or the starting offset when no piece was confirmed.
    /// This is the number to save. Bytes that were only handed to the network are not in it.
    /// </summary>
    public long ConfirmedOffset { get; init; }

    /// <summary>All bytes were sent and confirmed. It does NOT mean the server kept the file: ask <c>assets/check</c>.</summary>
    public bool AllSent { get; init; }
}

/// <summary>
/// A small client for the tus protocol (https://tus.io, the version the server speaks): start (POST), send in pieces (PATCH), ask
/// how far the server is (HEAD), drop an upload (DELETE). It makes NO decisions about tries, waiting or resuming: every call does
/// one thing and says how it ended; the engine decides. Addresses are short paths on the <see cref="HttpClient"/>'s server; the
/// address of an upload is accepted only in the form of <see cref="TusUploadPath"/>.
/// </summary>
public sealed class TusClient(HttpClient http, RemoteOptions? options = null)
{
    private const string UploadsPath = "api/v1/uploads";

    private readonly RemoteOptions _options = options ?? new RemoteOptions();

    /// <summary>POST: starts an upload. The value is the upload's path (<c>/api/v1/uploads/&lt;id&gt;</c>), safe to save.</summary>
    public Task<ServerResult<string>> CreateAsync(TusNewUpload upload, CancellationToken cancellationToken)
    {
        var metadata = new List<string>
        {
            Pair("filename", upload.FileName),
            Pair("sha256", upload.Sha256),
        };
        if (upload.LastModifiedMs is { } modified)
        {
            metadata.Add(Pair("lastModified", modified.ToString(CultureInfo.InvariantCulture)));
        }

        var request = NewRequest(HttpMethod.Post, new Uri(UploadsPath, UriKind.Relative));
        request.Headers.Add("Upload-Length", upload.Length.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("Upload-Metadata", string.Join(",", metadata));

        return ServerCall.SendAsync(
            http, _options, request,
            (response, _) =>
            {
                var status = (int)response.StatusCode;
                var location = response.Headers.Location?.OriginalString;
                return Task.FromResult(TusUploadPath.TryAccept(location, out var path)
                    ? ServerResult<string>.Success(status, path)
                    : ServerResult<string>.Failure(
                        ServerProblem.UnsafeAddress, status, "The server gave an upload address that this app does not accept."));
            },
            cancellationToken);
    }

    /// <summary>HEAD: how many bytes does the server have? 404 / 410 (<see cref="ServerProblem.NotFound"/>) means the upload is gone.</summary>
    public Task<ServerResult<TusOffset>> GetOffsetAsync(string uploadPath, CancellationToken cancellationToken)
    {
        if (!TusUploadPath.TryAccept(uploadPath, out var path))
        {
            return Task.FromResult(BadPath<TusOffset>());
        }

        return ServerCall.SendAsync(
            http, _options, NewRequest(HttpMethod.Head, TusUploadPath.ToRequestUri(path)),
            (response, _) =>
            {
                var status = (int)response.StatusCode;
                if (!TryGetOffset(response, out var offset))
                {
                    return Task.FromResult(ServerResult<TusOffset>.Failure(ServerProblem.ServerError, status, "The server did not say how many bytes it has."));
                }

                long? length = response.Headers.TryGetValues("Upload-Length", out var lengths)
                    && long.TryParse(lengths.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                        ? parsed
                        : null;
                return Task.FromResult(ServerResult<TusOffset>.Success(status, new TusOffset(offset, length)));
            },
            cancellationToken);
    }

    /// <summary>DELETE: asks the server to drop a half upload and free its space. The caller treats a failure as "never mind".</summary>
    public Task<ServerResult> DeleteAsync(string uploadPath, CancellationToken cancellationToken)
    {
        if (!TusUploadPath.TryAccept(uploadPath, out var path))
        {
            return Task.FromResult<ServerResult>(BadPath<bool>());
        }

        return ServerCall.SendAsync(http, _options, NewRequest(HttpMethod.Delete, TusUploadPath.ToRequestUri(path)), cancellationToken);
    }

    /// <summary>
    /// PATCH: sends the file from <paramref name="startOffset"/> to the end, in pieces of <see cref="RemoteOptions.PieceSizeBytes"/>,
    /// one request per piece, and stops at the first piece that does not end well. The file is opened ONCE, at the start offset
    /// (<paramref name="openFrom"/> gives a stream that starts there, it never has to seek) and read straight through.
    /// <para>
    /// A piece that makes no progress for <see cref="RemoteOptions.NoProgressLimit"/> counts as a network failure
    /// (<see cref="ServerProblem.CannotReach"/> with <see cref="ServerResult.NoProgress"/>). The caller's own cancel (Stop,
    /// Pause) is thrown as <see cref="OperationCanceledException"/>: the server keeps what it already got, and HEAD says how much.
    /// </para>
    /// </summary>
    /// <param name="totalLength">The size of the file (the same as at the start of the upload).</param>
    /// <param name="progress">
    /// Called after every write with the number of bytes of the file that have been handed to the network, counted from the start
    /// of the file. May be called from any thread. Not saved anywhere: only <see cref="TusSendResult.ConfirmedOffset"/> is.
    /// </param>
    public async Task<TusSendResult> SendAsync(
        string uploadPath,
        long startOffset,
        long totalLength,
        Func<long, CancellationToken, Task<Stream>> openFrom,
        Action<long>? progress,
        CancellationToken cancellationToken)
    {
        if (!TusUploadPath.TryAccept(uploadPath, out var path))
        {
            return Stopped(ServerProblem.UnsafeAddress, 0, "The upload address is not one this app accepts.", startOffset);
        }

        if (startOffset < 0 || startOffset > totalLength)
        {
            return Stopped(ServerProblem.OffsetChanged, 0, "The saved offset does not fit the file.", startOffset);
        }

        if (startOffset == totalLength)
        {
            return new TusSendResult { ConfirmedOffset = startOffset, AllSent = true };
        }

        Stream source;
        try
        {
            source = await openFrom(startOffset, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Stopped(ServerProblem.LocalFile, 0, exception.Message, startOffset);
        }

        await using (source)
        {
            var confirmed = startOffset;
            while (confirmed < totalLength)
            {
                var count = Math.Min(_options.PieceSizeBytes, totalLength - confirmed);
                var piece = await SendPieceAsync(TusUploadPath.ToRequestUri(path), confirmed, count, source, progress, cancellationToken);
                if (piece.Problem != ServerProblem.None)
                {
                    return Stopped(piece.Problem, piece.StatusCode, piece.Message, piece.ConfirmedOffset ?? confirmed, piece.NoProgress);
                }

                confirmed = piece.ConfirmedOffset!.Value;
            }

            return new TusSendResult { StatusCode = 204, ConfirmedOffset = confirmed, AllSent = true };
        }
    }

    private async Task<PieceResult> SendPieceAsync(
        Uri requestUri, long offset, long count, Stream source, Action<long>? progress, CancellationToken cancellationToken)
    {
        var limit = _options.NoProgressLimit;
        var watchdogFired = 0;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // await using: disposing the timer waits for a callback that is running, so it never touches a disposed token source.
        await using var timer = _options.Time.CreateTimer(
            _ =>
            {
                Interlocked.Exchange(ref watchdogFired, 1);
                linked.Cancel();
            },
            state: null,
            dueTime: limit,
            period: Timeout.InfiniteTimeSpan);

        long writtenInPiece = 0;
        var content = new ProgressContent(source, count, written =>
        {
            var total = Interlocked.Add(ref writtenInPiece, written);
            timer.Change(limit, Timeout.InfiniteTimeSpan); // progress: the 60 seconds start again
            progress?.Invoke(offset + total);
        });

        using var request = NewRequest(HttpMethod.Patch, requestUri);
        request.Headers.Add("Upload-Offset", offset.ToString(CultureInfo.InvariantCulture));
        request.Content = content;

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            var status = (int)response.StatusCode;
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); // answered: nothing to watch any more

            if (status == (int)HttpStatusCode.NoContent)
            {
                if (!TryGetOffset(response, out var newOffset))
                {
                    return PieceResult.Fail(ServerProblem.ServerError, status, "The server did not say how many bytes it has.", null);
                }

                // Anything but exactly "the bytes I just sent" means the server and the app disagree: stop and let HEAD sort it out.
                return newOffset == offset + count
                    ? PieceResult.Done(newOffset)
                    : PieceResult.Fail(ServerProblem.OffsetChanged, status, "The server has another number of bytes than expected.", newOffset);
            }

            var problem = status == (int)HttpStatusCode.Conflict ? ServerProblem.OffsetChanged : ServerResult.ProblemFor(status);
            return PieceResult.Fail(problem, status, await ServerCall.ReadMessageAsync(response, linked.Token), null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return content.SourceError is { } sourceError
                ? PieceResult.Fail(ServerProblem.LocalFile, 0, sourceError.Message, null)
                : Volatile.Read(ref watchdogFired) == 1
                    ? PieceResult.Fail(ServerProblem.CannotReach, 0, "The upload made no progress for too long.", null, noProgress: true)
                    : PieceResult.Fail(ServerProblem.CannotReach, 0, "The request timed out.", null, noProgress: true);
        }
        catch (Exception exception) when (content.SourceError is not null || ServerCall.IsNetworkFailure(exception))
        {
            return content.SourceError is { } sourceError
                ? PieceResult.Fail(ServerProblem.LocalFile, 0, sourceError.Message, null)
                : PieceResult.Fail(ServerProblem.CannotReach, 0, exception.Message, null);
        }
    }

    private static TusSendResult Stopped(ServerProblem problem, int status, string? message, long confirmedOffset, bool noProgress = false) =>
        new() { Problem = problem, StatusCode = status, Message = message, ConfirmedOffset = confirmedOffset, NoProgress = noProgress };

    private static ServerResult<T> BadPath<T>() =>
        ServerResult<T>.Failure(ServerProblem.UnsafeAddress, 0, "The upload address is not one this app accepts.");

    private static HttpRequestMessage NewRequest(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add("Tus-Resumable", "1.0.0");
        return request;
    }

    private static string Pair(string key, string value) => $"{key} {Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}";

    private static bool TryGetOffset(HttpResponseMessage response, out long offset)
    {
        offset = 0;
        return response.Headers.TryGetValues("Upload-Offset", out var values)
            && long.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out offset);
    }

    private sealed record PieceResult(ServerProblem Problem, int StatusCode, string? Message, long? ConfirmedOffset, bool NoProgress)
    {
        public static PieceResult Done(long offset) => new(ServerProblem.None, 204, null, offset, false);

        public static PieceResult Fail(ServerProblem problem, int status, string? message, long? serverOffset, bool noProgress = false) =>
            new(problem, status, message, serverOffset, noProgress);
    }
}
