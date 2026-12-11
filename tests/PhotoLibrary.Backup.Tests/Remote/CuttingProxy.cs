using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>
/// A small TCP go-between on this computer: the client talks to it, it talks to the real server. It does not understand HTTP, it only
/// counts. Once it is told to, it breaks the connection with a RESET (what a lost Wi-Fi or a closed adb link does to a real
/// connection) after exactly N bytes of a request: the server has received those N bytes and nothing more.
/// </summary>
internal sealed class CuttingProxy : IAsyncDisposable
{
    private static readonly byte[] ResponseStart = Encoding.ASCII.GetBytes("HTTP/1.1 ");

    private readonly TcpListener _listener;
    private readonly int _serverPort;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private readonly Task _accepting;
    private readonly List<Task> _connections = [];

    private int _responses;
    private int _cutAfterResponse = -1;
    private long _cutAfterBytes;
    private long _bytesSinceResponse;
    private bool _wasCut;

    private CuttingProxy(int serverPort)
    {
        _serverPort = serverPort;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptAsync();
    }

    public int Port { get; }

    /// <summary>True once the connection was really broken.</summary>
    public bool WasCut
    {
        get
        {
            lock (_lock)
            {
                return _wasCut;
            }
        }
    }

    public static CuttingProxy Start(int serverPort) => new(serverPort);

    /// <summary>
    /// Breaks the connection <paramref name="bytesIntoRequest"/> bytes after the <paramref name="responseNumber"/>-th answer the server
    /// gave through this proxy (so: inside the request that follows it). Once only.
    /// </summary>
    public void CutInsideRequestAfterAnswer(int responseNumber, long bytesIntoRequest)
    {
        lock (_lock)
        {
            _cutAfterResponse = responseNumber;
            _cutAfterBytes = bytesIntoRequest;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _accepting;
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // Stopping the listener ends the accept loop this way.
        }

        Task[] open;
        lock (_lock)
        {
            open = [.. _connections];
        }

        await Task.WhenAll(open);
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var client = await _listener.AcceptTcpClientAsync(_stop.Token);
            var connection = RunConnectionAsync(client);
            lock (_lock)
            {
                _connections.Add(connection);
            }
        }
    }

    private async Task RunConnectionAsync(TcpClient client)
    {
        using var upstream = new TcpClient();
        try
        {
            await upstream.ConnectAsync(IPAddress.Loopback, _serverPort, _stop.Token);
            var toServer = PumpToServerAsync(client, upstream);
            var toClient = PumpToClientAsync(upstream, client);
            await Task.WhenAny(toServer, toClient);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // A connection that ends badly is part of what this class is for.
        }
        finally
        {
            client.Dispose();
        }
    }

    private async Task PumpToServerAsync(TcpClient from, TcpClient to)
    {
        var buffer = new byte[16 * 1024];
        var source = from.GetStream();
        var target = to.GetStream();
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                {
                    return;
                }

                var allowed = AllowedBytes(read);
                if (allowed > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, allowed), _stop.Token);
                }

                if (allowed < read)
                {
                    Reset(from);
                    Reset(to);
                    return;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The other side went away.
        }
    }

    private async Task PumpToClientAsync(TcpClient from, TcpClient to)
    {
        var buffer = new byte[16 * 1024];
        var source = from.GetStream();
        var target = to.GetStream();
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                {
                    return;
                }

                lock (_lock)
                {
                    _responses += Count(buffer.AsSpan(0, read), ResponseStart);
                }

                await target.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The other side went away.
        }
    }

    /// <summary>How many of these <paramref name="read"/> request bytes may still go to the server. Fewer than <paramref name="read"/> = cut now.</summary>
    private int AllowedBytes(int read)
    {
        lock (_lock)
        {
            if (_wasCut || _cutAfterResponse < 0 || _responses < _cutAfterResponse)
            {
                return read;
            }

            var room = _cutAfterBytes - _bytesSinceResponse;
            if (read <= room)
            {
                _bytesSinceResponse += read;
                return read;
            }

            _wasCut = true;
            return (int)Math.Max(0, room);
        }
    }

    private static int Count(ReadOnlySpan<byte> data, ReadOnlySpan<byte> pattern)
    {
        var count = 0;
        while (data.IndexOf(pattern) is var at and >= 0)
        {
            count++;
            data = data[(at + pattern.Length)..];
        }

        return count;
    }

    /// <summary>Closes with a RESET instead of a polite goodbye: the other side sees "connection reset", not "end of stream".</summary>
    private static void Reset(TcpClient client)
    {
        try
        {
            client.Client.LingerState = new LingerOption(enable: true, seconds: 0);
            client.Close();
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            // Already closed.
        }
    }
}
