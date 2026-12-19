using System.Net;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>One request the pretend network saw.</summary>
internal sealed record SeenRequest(string Method, string Path, long? UploadOffset, long? ContentLength);

internal enum FaultKind
{
    /// <summary>The connection breaks after some bytes of the request body were sent.</summary>
    Cut,

    /// <summary>The connection goes silent after some bytes of the request body were sent: no byte, no answer, no error.</summary>
    Stall,

    /// <summary>The whole request is sent and the server does its work, but the answer is lost.</summary>
    LoseAnswer,
}

/// <summary>
/// What the test wants the pretend network to do: write down every request, refuse everything ("the server is off"), and break
/// or freeze one PATCH after some bytes. Shared by the handlers of one <see cref="RealServer"/>, so it lives on when the server
/// "restarts" and gets a new HTTP client.
/// </summary>
internal sealed class FaultState
{
    private readonly Lock _lock = new();
    private readonly List<SeenRequest> _seen = [];
    private int _patchCount;
    private int _faultAtPatch = -1;
    private FaultKind _faultKind;
    private long _faultAfterBytes;

    /// <summary>Every request, in order.</summary>
    public IReadOnlyList<SeenRequest> Seen
    {
        get
        {
            lock (_lock)
            {
                return [.. _seen];
            }
        }
    }

    /// <summary>True: every request fails at once with a network error (the server is off).</summary>
    public bool ServerDown
    {
        get => _serverDown;
        set => _serverDown = value;
    }

    private volatile bool _serverDown;

    /// <summary>Set when a stalled PATCH has started to stall, so a test knows when to move the clock.</summary>
    public TaskCompletionSource StallStarted { get; private set; } = NewSignal();

    /// <summary>The next upload START (POST to the uploads address) is not sent to the server: the pretend network answers this instead.</summary>
    public void AnswerNextStart(HttpStatusCode status, string text)
    {
        lock (_lock)
        {
            _startAnswer = (status, text);
        }
    }

    internal (HttpStatusCode Status, string Text)? TakeStartAnswer(HttpRequestMessage request)
    {
        lock (_lock)
        {
            if (request.Method != HttpMethod.Post || _startAnswer is null || !(request.RequestUri?.AbsolutePath.TrimEnd('/').EndsWith("/uploads", StringComparison.Ordinal) ?? false))
            {
                return null;
            }

            var answer = _startAnswer;
            _startAnswer = null;
            return answer;
        }
    }

    private (HttpStatusCode Status, string Text)? _startAnswer;

    /// <summary>
    /// The next <paramref name="count"/> HEAD or PATCH requests for an upload are answered 423 Locked by the pretend network (the real server does
    /// this while it still holds an upload for an earlier request that was cut: Wi-Fi off and on in the middle of a piece).
    /// </summary>
    public void LockUploadFor(int count)
    {
        lock (_lock)
        {
            _lockedAnswers = count;
        }
    }

    internal bool TakeLockedAnswer(HttpRequestMessage request)
    {
        lock (_lock)
        {
            var isUploadCall = (request.Method == HttpMethod.Head || request.Method == HttpMethod.Patch)
                               && (request.RequestUri?.AbsolutePath.Contains("/uploads/", StringComparison.Ordinal) ?? false);
            if (!isUploadCall || _lockedAnswers <= 0)
            {
                return false;
            }

            _lockedAnswers--;
            return true;
        }
    }

    private int _lockedAnswers;

    /// <summary>The server does everything the n-th PATCH from now on asks for, but the client never gets the answer (a timeout at the end of the last piece).</summary>
    public void LoseAnswerOfPatch(int patchNumber) => Plan(patchNumber, FaultKind.LoseAnswer, 0);

    /// <summary>Called for every request before it is sent on (method and path). A test can change something on the pretend phone at an exact moment.</summary>
    public Action<string, string>? OnRequest { get; set; }

    /// <summary>When set, HEAD on an upload says the server has this many bytes (so "all bytes are here" while the file is not saved).</summary>
    public long? PretendHeadOffset { get; set; }

    /// <summary>When set, <c>server/info</c> answers with this id: another server is at the address.</summary>
    public Guid? PretendedServerId { get; set; }

    /// <summary>Called after every write of a PATCH body with the bytes of that body written so far.</summary>
    public Action<long>? AfterWrite { get; set; }

    public int Count(string method) => Seen.Count(r => r.Method == method);

    /// <summary>Breaks the <paramref name="patchNumber"/>-th PATCH from now on (1 = the next one) after <paramref name="afterBytes"/> bytes of its body.</summary>
    public void CutPatch(int patchNumber, long afterBytes) => Plan(patchNumber, FaultKind.Cut, afterBytes);

    /// <summary>Freezes the <paramref name="patchNumber"/>-th PATCH from now on after <paramref name="afterBytes"/> bytes of its body.</summary>
    public void StallPatch(int patchNumber, long afterBytes)
    {
        StallStarted = NewSignal();
        Plan(patchNumber, FaultKind.Stall, afterBytes);
    }

    internal (FaultKind Kind, long AfterBytes)? Note(HttpRequestMessage request)
    {
        lock (_lock)
        {
            var offset = request.Headers.TryGetValues("Upload-Offset", out var values) && long.TryParse(values.FirstOrDefault(), out var parsed) ? parsed : (long?)null;
            _seen.Add(new SeenRequest(request.Method.Method, request.RequestUri?.AbsolutePath ?? "", offset, request.Content?.Headers.ContentLength));

            if (request.Method != HttpMethod.Patch)
            {
                return null;
            }

            _patchCount++;
            if (_patchCount == _faultAtPatch)
            {
                _faultAtPatch = -1;
                return (_faultKind, _faultAfterBytes);
            }

            return null;
        }
    }

    private void Plan(int patchNumber, FaultKind kind, long afterBytes)
    {
        lock (_lock)
        {
            _faultAtPatch = _patchCount + patchNumber;
            _faultKind = kind;
            _faultAfterBytes = afterBytes;
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>Sits between the client and the real (in-memory) server and does what <see cref="FaultState"/> says.</summary>
internal sealed class FaultHandler(FaultState state) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var fault = state.Note(request);
        state.OnRequest?.Invoke(request.Method.Method, request.RequestUri?.AbsolutePath ?? "");
        if (state.ServerDown)
        {
            throw new HttpRequestException("No connection could be made because the target machine actively refused it.");
        }

        if (state.TakeStartAnswer(request) is { } answer)
        {
            return new HttpResponseMessage(answer.Status) { Content = new StringContent(answer.Text) };
        }

        if (state.TakeLockedAnswer(request))
        {
            return new HttpResponseMessage(HttpStatusCode.Locked) { Content = new StringContent("Upload is locked.") };
        }

        if (request.Method == HttpMethod.Head && state.PretendHeadOffset is { } headOffset)
        {
            var head = new HttpResponseMessage(HttpStatusCode.OK);
            head.Headers.Add("Upload-Offset", headOffset.ToString(System.Globalization.CultureInfo.InvariantCulture));
            head.Headers.Add("Tus-Resumable", "1.0.0");
            return head;
        }

        if (state.PretendedServerId is { } pretended && request.RequestUri!.AbsolutePath.EndsWith("/server/info", StringComparison.Ordinal))
        {
            // Another server answers at this address (the same words, another id).
            var json = $$"""{"name":"PhotoLibrary","version":"1.0.0","setupDone":true,"storageReady":true,"serverName":"Other PC","serverId":"{{pretended}}"}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        }

        if (request.Content is not null && request.Method == HttpMethod.Patch && fault is not { Kind: FaultKind.LoseAnswer })
        {
            request.Content = new FaultyContent(request.Content, fault, state);
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (fault is { Kind: FaultKind.LoseAnswer })
        {
            // The server did its work (it may have saved the file), but the answer never arrives.
            response.Dispose();
            throw new HttpRequestException("The connection was lost before the answer arrived.");
        }

        return response;
    }

    /// <summary>The request body, passed on to the server through a stream that can break or freeze.</summary>
    private sealed class FaultyContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly (FaultKind Kind, long AfterBytes)? _fault;
        private readonly FaultState _state;

        public FaultyContent(HttpContent inner, (FaultKind, long)? fault, FaultState state)
        {
            _inner = inner;
            _fault = fault;
            _state = state;
            foreach (var header in inner.Headers)
            {
                Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _inner.Headers.ContentLength ?? 0;
            return _inner.Headers.ContentLength.HasValue;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            _inner.CopyToAsync(new FaultyStream(stream, _fault, _state, cancellationToken), cancellationToken);
    }

    private sealed class FaultyStream(Stream target, (FaultKind Kind, long AfterBytes)? fault, FaultState state, CancellationToken token) : Stream
    {
        private long _written;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _written;
            set => throw new NotSupportedException();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (fault is { } f && _written + buffer.Length > f.AfterBytes)
            {
                var allowed = (int)Math.Max(0, f.AfterBytes - _written);
                await target.WriteAsync(buffer[..allowed], cancellationToken);
                await target.FlushAsync(cancellationToken);
                _written += allowed;

                if (f.Kind == FaultKind.Cut)
                {
                    throw new IOException("The connection was cut.");
                }

                state.StallStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, token); // frozen until the caller gives up
            }

            await target.WriteAsync(buffer, cancellationToken);
            _written += buffer.Length;
            state.AfterWrite?.Invoke(_written);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() => target.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => target.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
