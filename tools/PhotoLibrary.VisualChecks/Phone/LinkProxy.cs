using System.Net;
using System.Net.Sockets;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>One plain HTTP request that went through a <see cref="LinkProxy"/>: its first line, and whether a login was in it.</summary>
public sealed record PlainRequest(DateTime TimeUtc, string Line, bool HasLogin);

/// <summary>
/// A small go-between on this computer: the phone's <c>adb reverse</c> link points at the proxy, the proxy passes every connection on to
/// the server. It exists because <c>adb reverse --remove</c> alone does NOT cut a connection that is already open (task 3.4 learned that
/// the app keeps its HTTP connection): a real "the link broke in the middle of an upload" needs the connection itself to break.
/// <list type="bullet">
/// <item><see cref="Cut"/>: every open connection is reset (a TCP RST, like a cable pulled) and nothing listens any more.</item>
/// <item><see cref="Restore"/>: it listens again on the same port, so the same <c>adb reverse</c> link works again.</item>
/// <item><see cref="Target"/>: the server's port; a restarted server has a new one and the phone's link does not change.</item>
/// </list>
/// Bytes are counted so the check can tell "something moved" from "nothing moved" (a paused upload sends nothing).
/// </summary>
public sealed class LinkProxy : IAsyncDisposable
{
    private readonly object _lock = new();
    private readonly List<(Socket Phone, Socket Server)> _pairs = [];
    private readonly CancellationTokenSource _stop = new();
    private Socket? _listener;
    private long _toServer;
    private long _fromServer;

    public LinkProxy(int port)
    {
        Port = port;
    }

    /// <summary>The port the proxy listens on (the phone's reverse link points here).</summary>
    public int Port { get; }

    /// <summary>The server's port. Change it after the server was started again.</summary>
    public int Target { get; set; }

    /// <summary>
    /// A speed limit for what goes from the phone to the server, in bytes per second (0 = no limit). Task 3.8c: a check that has to
    /// act while an upload is going on (tap the notification's Stop button) needs an upload that lasts long enough on any phone.
    /// May be changed at any time; it is read again for every piece.
    /// </summary>
    public long MaxBytesPerSecondToServer
    {
        get => Interlocked.Read(ref _limit);
        set => Interlocked.Exchange(ref _limit, value);
    }

    private long _limit;

    /// <summary>Every answer of the server reaches the phone this many milliseconds late (0 = off). Makes a slow lookup that a screenshot can catch. May be changed at any time.</summary>
    public int ResponseDelayMs
    {
        get => Volatile.Read(ref _responseDelayMs);
        set => Volatile.Write(ref _responseDelayMs, value);
    }

    private int _responseDelayMs;

    /// <summary>
    /// While true, the proxy answers every "start an upload" request (<c>POST /api/v1/uploads</c>) of the phone with a 400 of its own and never
    /// passes it on. Task 3.8e: it makes the server "refuse" a file (three tries in a row, the file lands in "Not accepted" as Refused) so that
    /// "Try again" can be driven on the real phone. May be changed at any time.
    /// </summary>
    public bool RefuseUploadStarts
    {
        get => Volatile.Read(ref _refuseStarts) == 1;
        set => Volatile.Write(ref _refuseStarts, value ? 1 : 0);
    }

    private int _refuseStarts;
    private int _refusedCount;

    /// <summary>How many "start an upload" requests were answered with a 400 by <see cref="RefuseUploadStarts"/>.</summary>
    public int RefusedStarts => Volatile.Read(ref _refusedCount);

    private static readonly byte[] StartPrefix = "POST /api/v1/uploads "u8.ToArray();
    private static readonly byte[] RefusalAnswer =
        "HTTP/1.1 400 Bad Request\r\nContent-Type: text/plain\r\nContent-Length: 38\r\nConnection: keep-alive\r\n\r\nThe check's go-between refuses this.\r\n"u8.ToArray();

    private readonly List<PlainRequest> _recording = [];

    /// <summary>Every request the phone sent through this go-between since <see cref="ClearRecording"/> (check 5.4: nothing private over plain HTTP).</summary>
    public IReadOnlyList<PlainRequest> Recording
    {
        get
        {
            lock (_recording)
            {
                return [.. _recording];
            }
        }
    }

    public void ClearRecording()
    {
        lock (_recording)
        {
            _recording.Clear();
        }
    }

    /// <summary>The request that starts in this piece, or null when the piece is something else (the body of an upload).</summary>
    public static PlainRequest? ReadRequest(ReadOnlySpan<byte> piece, DateTime timeUtc)
    {
        var text = System.Text.Encoding.Latin1.GetString(piece[..Math.Min(piece.Length, 16 * 1024)]);
        var end = text.IndexOf("\r\n", StringComparison.Ordinal);
        if (end < 0 || !System.Text.RegularExpressions.Regex.IsMatch(text[..end], @"^[A-Z]{3,7} \S+ HTTP/1\.[01]$"))
        {
            return null;
        }

        // The signature of a photo's link is as good as a login for that photo: it counts too, and never gets into a log.
        var line = text[..end];
        var signed = line.IndexOf('?', StringComparison.Ordinal);
        return new PlainRequest(
            timeUtc, signed < 0 ? line : line[..signed] + "?...", signed >= 0 || text.Contains("\r\nAuthorization:", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Bytes passed from the phone to the server so far.</summary>
    public long BytesToServer => Interlocked.Read(ref _toServer);

    /// <summary>Bytes passed from the server to the phone so far.</summary>
    public long BytesFromServer => Interlocked.Read(ref _fromServer);

    public bool IsListening
    {
        get
        {
            lock (_lock)
            {
                return _listener is not null;
            }
        }
    }

    /// <summary>Picks a free port the proxy can have.</summary>
    public static int FindFreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_listener is not null)
            {
                return;
            }

            // Both IPv4 and IPv6: adb's PC end may connect to "localhost" either way.
            var listener = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp) { DualMode = true };
            listener.Bind(new IPEndPoint(IPAddress.IPv6Any, Port));
            listener.Listen(64);
            _listener = listener;
            _ = Task.Run(() => AcceptLoopAsync(listener));
        }
    }

    /// <summary>The link breaks: every open connection is reset and no new one is taken.</summary>
    public void Cut()
    {
        Socket? listener;
        List<(Socket Phone, Socket Server)> open;
        lock (_lock)
        {
            listener = _listener;
            _listener = null;
            open = [.. _pairs];
            _pairs.Clear();
        }

        listener?.Close();
        foreach (var (phone, server) in open)
        {
            Reset(phone);
            Reset(server);
        }
    }

    /// <summary>The link is back (a new listener on the same port).</summary>
    public void Restore() => Start();

    private async Task AcceptLoopAsync(Socket listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket phone;
            try
            {
                phone = await listener.AcceptAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(phone));
        }
    }

    private async Task ServeAsync(Socket phone)
    {
        var server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            phone.NoDelay = true;
            await server.ConnectAsync(new IPEndPoint(IPAddress.Loopback, Target), _stop.Token);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The server is off: the phone's connection ends at once, as it would with a dead server.
            Reset(phone);
            server.Dispose();
            return;
        }

        lock (_lock)
        {
            _pairs.Add((phone, server));
        }

        try
        {
            await Task.WhenAny(Pump(phone, server, toServer: true), Pump(server, phone, toServer: false));
        }
        finally
        {
            lock (_lock)
            {
                _pairs.RemoveAll(pair => pair.Phone == phone);
            }

            Close(phone);
            Close(server);
        }
    }

    private async Task Pump(Socket from, Socket to, bool toServer)
    {
        var buffer = new byte[64 * 1024];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long sinceLimitChanged = 0;
        long lastLimit = 0;
        try
        {
            while (true)
            {
                var read = await from.ReceiveAsync(buffer, SocketFlags.None, _stop.Token);
                if (read == 0)
                {
                    return;
                }

                if (toServer && ReadRequest(buffer.AsSpan(0, read), DateTime.UtcNow) is { } request)
                {
                    lock (_recording)
                    {
                        _recording.Add(request);
                    }
                }

                if (toServer && Volatile.Read(ref _refuseStarts) == 1 && buffer.AsSpan(0, read).StartsWith(StartPrefix))
                {
                    // Answer for the server: the request never reaches it (nothing to clean up there).
                    Interlocked.Increment(ref _refusedCount);
                    await from.SendAsync(RefusalAnswer, SocketFlags.None, _stop.Token);
                    continue;
                }

                if (!toServer && Volatile.Read(ref _responseDelayMs) is var late and > 0)
                {
                    await Task.Delay(late, _stop.Token);
                }

                await to.SendAsync(buffer.AsMemory(0, read), SocketFlags.None, _stop.Token);
                Interlocked.Add(ref (toServer ? ref _toServer : ref _fromServer), read);

                // The speed limit (phone to server only): keep the average at the limit by waiting when ahead of it.
                var limit = toServer ? Interlocked.Read(ref _limit) : 0;
                if (limit != lastLimit)
                {
                    lastLimit = limit;
                    sinceLimitChanged = 0;
                    clock.Restart();
                }

                if (limit > 0)
                {
                    sinceLimitChanged += read;
                    var ahead = TimeSpan.FromSeconds((double)sinceLimitChanged / limit) - clock.Elapsed;
                    if (ahead > TimeSpan.FromMilliseconds(20))
                    {
                        await Task.Delay(ahead, _stop.Token);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // One side ended or was reset: the other side is closed by ServeAsync.
        }
    }

    private static void Reset(Socket socket)
    {
        try
        {
            socket.LingerState = new LingerOption(true, 0); // closing sends a RST, not a polite end
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }

        Close(socket);
    }

    private static void Close(Socket socket)
    {
        try
        {
            socket.Close();
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }
    }

    public ValueTask DisposeAsync()
    {
        _stop.Cancel();
        Cut();
        _stop.Dispose();
        return ValueTask.CompletedTask;
    }
}
