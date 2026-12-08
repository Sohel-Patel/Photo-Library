using System.Net;
using System.Net.Sockets;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// The "laptop is gone" case (check 3.4): a listener that ACCEPTS every connection and never answers. The phone's "who are you?"
/// question must give up after its own time limit (3 s), and when it gives up it closes its connection. Listens on this computer
/// only. It remembers when each connection came and when the other side closed it, so the check can measure how long the app waited.
/// </summary>
public sealed class SilentServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<TcpClient> _held = [];
    private readonly List<(DateTime Accepted, DateTime? Closed)> _connections = [];
    private readonly List<Task> _watchers = [];
    private readonly Task _loop;

    private SilentServer(int port)
    {
        Port = port;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _loop = Task.Run(RunAsync);
    }

    public int Port { get; }

    /// <summary>Every connection it accepted, oldest first: when it came (UTC) and when the other side closed it (null: still open).</summary>
    public IReadOnlyList<(DateTime Accepted, DateTime? Closed)> Connections
    {
        get
        {
            lock (_connections)
            {
                return [.. _connections];
            }
        }
    }

    public static SilentServer Start() => new(PublishedServer.FindFreePort());

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                int index;
                lock (_connections)
                {
                    _connections.Add((DateTime.UtcNow, null));
                    index = _connections.Count - 1;
                }

                lock (_held)
                {
                    _held.Add(client); // kept open: never answered, never closed by us
                    _watchers.Add(WatchAsync(client, index));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
        }
    }

    // Reads and throws away what the other side sends; the read ends when the other side closes the connection.
    private async Task WatchAsync(TcpClient client, int index)
    {
        var buffer = new byte[1024];
        try
        {
            var stream = client.GetStream();
            while (await stream.ReadAsync(buffer, _stop.Token) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException or InvalidOperationException)
        {
            // closed or reset: the same as a close for this purpose
        }

        if (_stop.IsCancellationRequested)
        {
            return;
        }

        lock (_connections)
        {
            _connections[index] = (_connections[index].Accepted, DateTime.UtcNow);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _loop;
        Task[] watchers;
        lock (_held)
        {
            watchers = [.. _watchers];
        }

        await Task.WhenAll(watchers);
        lock (_held)
        {
            foreach (var client in _held)
            {
                client.Dispose();
            }

            _held.Clear();
        }

        _stop.Dispose();
    }
}
