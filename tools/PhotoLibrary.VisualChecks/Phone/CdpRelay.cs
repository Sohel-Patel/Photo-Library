using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// A small relay between Playwright and the WebView's debug port, for WebViews that do not know one command.
/// Playwright always sends <c>Browser.setDownloadBehavior</c> when it connects. An Android WebView older than about
/// version 139 (the one in the Android 16 emulator image is 133) answers "Browser context management is not supported."
/// and Playwright gives up. The relay answers that one command itself with an empty "ok" and passes everything else on,
/// unchanged. The app is a WebView, not a browser: it has no downloads of its own that this command could change.
/// It is used only when the direct connection failed with exactly that message (<see cref="IsTheKnownProblem"/>).
/// </summary>
public sealed class CdpRelay : IAsyncDisposable
{
    private const string Command = "Browser.setDownloadBehavior";

    private readonly int _upstreamPort;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = [];
    private Task? _accepting;

    private CdpRelay(int upstreamPort, int port)
    {
        _upstreamPort = upstreamPort;
        Port = port;
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
    }

    /// <summary>The port Playwright connects to instead of the WebView's forwarded port.</summary>
    public int Port { get; }

    /// <summary>Starts a relay in front of the debug port that is forwarded to <paramref name="upstreamPort"/>.</summary>
    public static CdpRelay Start(int upstreamPort, int port)
    {
        var relay = new CdpRelay(upstreamPort, port);
        relay._listener.Start();
        relay._accepting = Task.Run(relay.AcceptLoopAsync);
        return relay;
    }

    /// <summary>True when Playwright's error text is the known "this WebView does not know setDownloadBehavior" problem.</summary>
    public static bool IsTheKnownProblem(string errorText) =>
        errorText.Contains("Browser context management is not supported", StringComparison.OrdinalIgnoreCase)
        || errorText.Contains(Command, StringComparison.Ordinal);

    /// <summary>
    /// What to answer to a text message from Playwright: for the one command the WebView does not know, the finished answer
    /// (the same id, an empty result). Null for every other message: it is passed on.
    /// </summary>
    public static string? LocalAnswer(string message)
    {
        try
        {
            if (JsonNode.Parse(message) is JsonObject { } request
                && request["method"]?.GetValue<string>() == Command
                && request["id"] is JsonNode id)
            {
                var answer = new JsonObject { ["id"] = id.DeepClone(), ["result"] = new JsonObject() };
                // A command for a page session (a "sessionId" in the message) is answered with the same session id.
                if (request["sessionId"] is JsonNode session)
                {
                    answer["sessionId"] = session.DeepClone();
                }

                return answer.ToJsonString();
            }
        }
        catch (JsonException)
        {
            // Not JSON: not ours, pass it on.
        }
        catch (InvalidOperationException)
        {
            // "method" is not a text: pass it on.
        }

        return null;
    }

    /// <summary>
    /// The answer of <c>/json/version</c> with the web socket address pointed at the relay (host and port), so that
    /// Playwright's web socket comes to the relay too.
    /// </summary>
    public static string PointVersionAtRelay(string versionJson, int relayPort)
    {
        var version = JsonNode.Parse(versionJson) as JsonObject ?? throw new VisualCheckException("The WebView's /json/version is not a JSON object.");
        if (version["webSocketDebuggerUrl"]?.GetValue<string>() is { } url && Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            version["webSocketDebuggerUrl"] = $"ws://127.0.0.1:{relayPort}{parsed.PathAndQuery}";
        }

        return version.ToJsonString();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Close();
        try
        {
            if (_accepting is not null)
            {
                await _accepting;
            }

            await Task.WhenAll(_connections.ToArray());
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpListenerException or ObjectDisposedException or WebSocketException)
        {
            // Closing the listener and the sockets ends the loops with these.
        }

        _stop.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            var work = Task.Run(() => HandleAsync(context));
            lock (_connections)
            {
                _connections.Add(work);
            }
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            if (context.Request.IsWebSocketRequest)
            {
                await RelaySocketAsync(context);
                return;
            }

            // Plain HTTP (/json/version, /json/list): ask the WebView and give its answer back.
            using var http = new HttpClient();
            var path = context.Request.Url!.PathAndQuery;
            var text = await http.GetStringAsync($"http://127.0.0.1:{_upstreamPort}{path}", _stop.Token);
            if (path.StartsWith("/json/version", StringComparison.Ordinal))
            {
                text = PointVersionAtRelay(text, Port);
            }

            var bytes = Encoding.UTF8.GetBytes(text);
            context.Response.ContentType = "application/json; charset=UTF-8";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes, _stop.Token);
            context.Response.Close();
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpListenerException or HttpRequestException or WebSocketException or ObjectDisposedException)
        {
            context.Response.Abort();
        }
    }

    private async Task RelaySocketAsync(HttpListenerContext context)
    {
        var webSocketContext = await context.AcceptWebSocketAsync(subProtocol: null);
        using var clientSocket = webSocketContext.WebSocket;
        using var upstreamSocket = new ClientWebSocket();
        await upstreamSocket.ConnectAsync(new Uri($"ws://127.0.0.1:{_upstreamPort}{context.Request.Url!.PathAndQuery}"), _stop.Token);

        var client = new Side(clientSocket);
        var upstream = new Side(upstreamSocket);

        // The two directions run side by side; when one ends, the other is stopped.
        using var both = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var fromPlaywright = PumpAsync(client, upstream, answerLocally: true, both.Token);
        var fromWebView = PumpAsync(upstream, client, answerLocally: false, both.Token);
        await Task.WhenAny(fromPlaywright, fromWebView);
        await both.CancelAsync();
        try
        {
            await Task.WhenAll(fromPlaywright, fromWebView);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            // One side went away.
        }
    }

    /// <summary>
    /// Copies whole messages from <paramref name="from"/> to <paramref name="to"/>. In the direction from Playwright
    /// (<paramref name="answerLocally"/>) the one unknown command is answered back to Playwright instead of being passed on.
    /// </summary>
    private static async Task PumpAsync(Side from, Side to, bool answerLocally, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (from.Socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            message.SetLength(0);
            WebSocketReceiveResult received;
            do
            {
                received = await from.Socket.ReceiveAsync(buffer, cancellationToken);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    await to.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None);
                    return;
                }

                message.Write(buffer, 0, received.Count);
            }
            while (!received.EndOfMessage);

            var bytes = message.ToArray();
            if (answerLocally && received.MessageType == WebSocketMessageType.Text
                && LocalAnswer(Encoding.UTF8.GetString(bytes)) is { } answer)
            {
                // "from" is Playwright here: the answer goes back the way the question came, and the WebView never sees it.
                await from.SendAsync(Encoding.UTF8.GetBytes(answer), WebSocketMessageType.Text, cancellationToken);
                continue;
            }

            await to.SendAsync(bytes, received.MessageType, cancellationToken);
        }
    }

    /// <summary>One end of the relay. A web socket may send only one message at a time, and both pumps can send to the same end.</summary>
    private sealed class Side(WebSocket socket)
    {
        private readonly SemaphoreSlim _sending = new(1, 1);

        public WebSocket Socket { get; } = socket;

        public async Task SendAsync(byte[] bytes, WebSocketMessageType type, CancellationToken cancellationToken)
        {
            await _sending.WaitAsync(cancellationToken);
            try
            {
                await Socket.SendAsync(bytes, type, endOfMessage: true, cancellationToken);
            }
            finally
            {
                _sending.Release();
            }
        }
    }
}
