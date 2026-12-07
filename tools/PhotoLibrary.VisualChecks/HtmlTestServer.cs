using System.Net;
using System.Text;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// A tiny web server that answers EVERY address with an ordinary HTML page, like a router's login page would. The phone app
/// must say "this is not a PhotoLibrary server". It listens on this computer only (check 3.2).
/// </summary>
public sealed class HtmlTestServer : IAsyncDisposable
{
    private const string Page = "<html><head><title>Router</title></head><body><h1>Welcome to your router</h1></body></html>";

    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    private HtmlTestServer(int port)
    {
        Port = port;
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        _loop = Task.Run(RunAsync);
    }

    public int Port { get; }

    /// <summary>How many requests it has answered.</summary>
    public int Requests { get; private set; }

    public static HtmlTestServer Start() => new(PublishedServer.FindFreePort());

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var context = await _listener.GetContextAsync();
                Requests++;
                var bytes = Encoding.UTF8.GetBytes(Page);
                context.Response.ContentType = "text/html; charset=utf-8";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return; // stopped
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Close();
        await _loop;
        _stop.Dispose();
    }
}
