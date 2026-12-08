using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Task 3.Ra: the relay that lets Playwright talk to an older WebView (the emulator's) which does not know
/// "Browser.setDownloadBehavior". The reading of messages is plain logic; one test runs a made-up WebView.
/// </summary>
public sealed class CdpRelayTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public void TheUnknownCommand_GetsAnEmptyOkWithTheSameId()
    {
        var answer = CdpRelay.LocalAnswer("""{"id":7,"method":"Browser.setDownloadBehavior","params":{"behavior":"allowAndName"}}""");

        var json = JsonNode.Parse(answer!)!;
        Assert.Equal(7, json["id"]!.GetValue<int>());
        Assert.NotNull(json["result"]);
        Assert.Empty(json["result"]!.AsObject());
    }

    [Fact]
    public void TheUnknownCommand_ForAPageSession_KeepsTheSessionId()
    {
        var answer = CdpRelay.LocalAnswer("""{"id":3,"sessionId":"ABC","method":"Browser.setDownloadBehavior"}""");

        Assert.Equal("ABC", JsonNode.Parse(answer!)!["sessionId"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"id":1,"method":"Page.enable"}""")]
    [InlineData("""{"id":1,"method":"Browser.getVersion"}""")]
    [InlineData("""{"id":1}""")]
    [InlineData("""{"id":1,"method":5}""")]
    [InlineData("not json at all")]
    [InlineData("")]
    public void EveryOtherMessage_IsPassedOn(string message)
    {
        Assert.Null(CdpRelay.LocalAnswer(message));
    }

    [Fact]
    public void TheKnownProblem_IsRecognisedFromPlaywrightsText()
    {
        Assert.True(CdpRelay.IsTheKnownProblem("Protocol error (Browser.setDownloadBehavior): Browser context management is not supported."));
        Assert.False(CdpRelay.IsTheKnownProblem("socket hang up (ECONNRESET)"));
    }

    [Fact]
    public void VersionAnswer_IsPointedAtTheRelay()
    {
        var changed = CdpRelay.PointVersionAtRelay(
            """{"Browser":"Chrome/133.0","webSocketDebuggerUrl":"ws://127.0.0.1:50000/devtools/browser"}""", 61234);

        var json = JsonNode.Parse(changed)!;
        Assert.Equal("ws://127.0.0.1:61234/devtools/browser", json["webSocketDebuggerUrl"]!.GetValue<string>());
        Assert.Equal("Chrome/133.0", json["Browser"]!.GetValue<string>());
    }

    [Fact]
    public async Task Relay_AnswersTheUnknownCommandItself_AndPassesEverythingElseThrough()
    {
        await using var webView = new FakeWebView();
        await using var relay = CdpRelay.Start(webView.Port, FreePort());

        // 1. The version answer comes through the relay and names the relay's port.
        using var http = new HttpClient();
        var version = JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{relay.Port}/json/version"))!;
        var socketUrl = new Uri(version["webSocketDebuggerUrl"]!.GetValue<string>());
        Assert.Equal(relay.Port, socketUrl.Port);

        // 2. The web socket: the unknown command is answered by the relay, another message reaches the WebView and its answer comes back.
        using var socket = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(Wait);
        await socket.ConnectAsync(socketUrl, timeout.Token);

        await SendTextAsync(socket, """{"id":1,"method":"Browser.setDownloadBehavior"}""", timeout.Token);
        var first = JsonNode.Parse(await ReceiveTextAsync(socket, timeout.Token))!;
        Assert.Equal(1, first["id"]!.GetValue<int>());
        Assert.Empty(first["result"]!.AsObject());

        await SendTextAsync(socket, """{"id":2,"method":"Browser.getVersion"}""", timeout.Token);
        var second = JsonNode.Parse(await ReceiveTextAsync(socket, timeout.Token))!;
        Assert.Equal(2, second["id"]!.GetValue<int>());
        Assert.Equal("fake-webview", second["result"]!["product"]!.GetValue<string>());

        // The WebView saw only the second message.
        Assert.Equal(["Browser.getVersion"], webView.MethodsSeen);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static Task SendTextAsync(ClientWebSocket socket, string text, CancellationToken token) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, token);

    private static async Task<string> ReceiveTextAsync(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        var result = await socket.ReceiveAsync(buffer, token);
        return Encoding.UTF8.GetString(buffer, 0, result.Count);
    }

    /// <summary>A made-up WebView debug port: /json/version and a web socket that answers every command with its product name.</summary>
    private sealed class FakeWebView : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        public FakeWebView()
        {
            Port = FreePort();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _listener.Start();
            _loop = Task.Run(LoopAsync);
        }

        public int Port { get; }

        public List<string> MethodsSeen { get; } = [];

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Close();
            try
            {
                await _loop;
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or OperationCanceledException)
            {
                // The listener was closed.
            }

            _stop.Dispose();
        }

        private async Task LoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                var context = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleAsync(context));
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            if (context.Request.IsWebSocketRequest)
            {
                var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                var buffer = new byte[16 * 1024];
                while (socket.State == WebSocketState.Open)
                {
                    var received = await socket.ReceiveAsync(buffer, _stop.Token);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    var request = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, received.Count))!;
                    lock (MethodsSeen)
                    {
                        MethodsSeen.Add(request["method"]!.GetValue<string>());
                    }

                    var answer = new JsonObject
                    {
                        ["id"] = request["id"]!.DeepClone(),
                        ["result"] = new JsonObject { ["product"] = "fake-webview" },
                    }.ToJsonString();
                    await socket.SendAsync(Encoding.UTF8.GetBytes(answer), WebSocketMessageType.Text, true, _stop.Token);
                }

                return;
            }

            var json = $$"""{"Browser":"fake","webSocketDebuggerUrl":"ws://127.0.0.1:{{Port}}/devtools/browser/abc"}""";
            var bytes = Encoding.UTF8.GetBytes(json);
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(bytes, _stop.Token);
            context.Response.Close();
        }
    }
}
