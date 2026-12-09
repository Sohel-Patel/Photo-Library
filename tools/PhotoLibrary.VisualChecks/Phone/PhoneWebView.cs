using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// The page inside the app's WebView, seen from this computer. The app (a Debug build) opens a debug socket named
/// "webview_devtools_remote_&lt;process id&gt;". adb forwards it to a port here, and Playwright connects to that port
/// like it does to Chrome. Taps are real finger taps (adb "input tap"), so the check also proves that the page reacts to a finger.
/// </summary>
/// <summary>
/// The app's WebView is not in the screen dump: the screen is off, the app is not in front, or ANOTHER window covers it (a password
/// manager's "Save password?" sheet). A tap helper that knows the sheet closes it and tries once more; the text is the old message.
/// </summary>
public sealed class WebViewNotOnScreenException()
    : VisualCheckException("The app's WebView is not on the screen (is the screen on and the app in front?).");

public sealed class PhoneWebView : IAsyncDisposable
{
    /// <summary>The page of the app inside the WebView has this address (the MAUI Blazor "app" host).</summary>
    public const string PageAddress = "https://0.0.0.1/";

    private readonly Adb _adb;
    private readonly int _port;
    private readonly IBrowser _browser;
    private bool _forwardRemoved;

    private readonly CdpRelay? _relay;

    private PhoneWebView(Adb adb, int port, IBrowser browser, IPage page, CdpRelay? relay)
    {
        _adb = adb;
        _port = port;
        _browser = browser;
        Page = page;
        _relay = relay;
    }

    /// <summary>The page of the app.</summary>
    public IPage Page { get; }

    /// <summary>The name of the WebView debug socket of the app process <paramref name="processId"/>.</summary>
    public static string DebugSocketName(int processId) =>
        string.Create(CultureInfo.InvariantCulture, $"webview_devtools_remote_{processId}");

    /// <summary>
    /// Forwards the debug socket, connects Playwright, and waits until the app's page is there.
    /// Throws a <see cref="VisualCheckException"/> when it cannot be done in <paramref name="timeout"/>.
    /// </summary>
    public static async Task<PhoneWebView> ConnectAsync(
        Adb adb, IBrowserType browserType, int processId, TimeSpan timeout, Action<IPage> watch, CancellationToken cancellationToken)
    {
        var port = FreePort();
        await adb.RunAsync(["forward", $"tcp:{port}", $"localabstract:{DebugSocketName(processId)}"], cancellationToken);

        IBrowser? browser = null;
        CdpRelay? relay = null;
        try
        {
            var stopAt = DateTime.UtcNow + timeout;
            string lastProblem = "";
            while (DateTime.UtcNow < stopAt)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    browser ??= await browserType.ConnectOverCDPAsync($"http://127.0.0.1:{relay?.Port ?? port}", new BrowserTypeConnectOverCDPOptions { Timeout = 10_000 });
                    var page = browser.Contexts.SelectMany(context => context.Pages)
                        .FirstOrDefault(candidate => candidate.Url.StartsWith(PageAddress, StringComparison.Ordinal));
                    if (page is not null)
                    {
                        watch(page);
                        return new PhoneWebView(adb, port, browser, page, relay);
                    }

                    lastProblem = "connected, but the app's page is not open yet";
                }
                catch (PlaywrightException ex)
                {
                    lastProblem = ex.Message.Split('\n')[0];
                    if (relay is null && CdpRelay.IsTheKnownProblem(ex.Message))
                    {
                        // An older WebView (the emulator's, version 133) does not know a command Playwright always sends: go through the relay.
                        relay = CdpRelay.Start(port, FreePort());
                    }
                }
                catch (TimeoutException ex)
                {
                    // One try took longer than its 10 s (a busy emulator right after a camera or navigation change, task 3.Rc-1): try again until
                    // the whole time limit is used up, instead of giving up the whole check.
                    lastProblem = ex.Message.Split('\n')[0];
                }

                await Task.Delay(500, cancellationToken);
            }

            throw new VisualCheckException($"The app's page did not open in {timeout.TotalSeconds:0} seconds ({lastProblem}).");
        }
        catch
        {
            if (browser is not null)
            {
                await browser.CloseAsync();
            }

            if (relay is not null)
            {
                await relay.DisposeAsync();
            }

            await adb.RunAsync(["forward", "--remove", $"tcp:{port}"], CancellationToken.None);
            throw;
        }
    }

    /// <summary>Where an element is: its box in CSS pixels, the pixel ratio, and where the WebView is on the phone screen.</summary>
    public async Task<PageElementPlace> LocateAsync(string selector, CancellationToken cancellationToken)
    {
        var box = await Page.EvaluateAsync<double[]?>(
            """
            (selector) => {
                const element = document.querySelector(selector);
                if (!element) { return null; }
                element.scrollIntoView({ block: 'center' });
                const r = element.getBoundingClientRect();
                return [r.left, r.top, r.width, r.height, window.devicePixelRatio];
            }
            """,
            selector) ?? throw new VisualCheckException($"'{selector}' is not on the page.");

        var webView = PhoneScreen.WebViewPlace(await _adb.RunAsync(["exec-out", "uiautomator", "dump", "/dev/tty"], cancellationToken))
            ?? throw new WebViewNotOnScreenException();
        return new PageElementPlace(box[0], box[1], box[2], box[3], box[4], webView);
    }

    /// <summary>
    /// A real tap with a finger: finds the element, turns its middle into a screen pixel
    /// (<see cref="PhoneScreen.TapPoint"/>) and sends "adb shell input tap".
    /// </summary>
    public async Task TapAsync(string selector, CancellationToken cancellationToken)
    {
        var place = await LocateAsync(selector, cancellationToken);
        // A dialog or a button may still be moving when it appears (the first tap on it was missed once): wait until it stands still.
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(150, cancellationToken);
            var next = await LocateAsync(selector, cancellationToken);
            var still = Math.Abs(next.Left - place.Left) < 1 && Math.Abs(next.Top - place.Top) < 1 && Math.Abs(next.Width - place.Width) < 1 && Math.Abs(next.Height - place.Height) < 1;
            place = next;
            if (still)
            {
                break;
            }
        }

        var (x, y) = PhoneScreen.TapPoint(place.Left + (place.Width / 2), place.Top + (place.Height / 2), place.PixelRatio, place.WebView);

        await _adb.RunAsync(["shell", "input", "tap", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)], cancellationToken);
    }

    private ScreenRect? _webViewPlace;

    /// <summary>Where the WebView is on the screen (read once with uiautomator, which is slow; it does not move while the app is in front).</summary>
    public async Task<ScreenRect> WebViewPlaceAsync(CancellationToken cancellationToken) =>
        _webViewPlace ??= PhoneScreen.WebViewPlace(await _adb.RunAsync(["exec-out", "uiautomator", "dump", "/dev/tty"], cancellationToken))
            ?? throw new WebViewNotOnScreenException();

    /// <summary>The screen pixel (real pixels) of a point of the page given in CSS pixels, relative to the page's visible area.</summary>
    public async Task<(int X, int Y)> ScreenPointAsync(double cssX, double cssY, CancellationToken cancellationToken)
    {
        var ratio = await Page.EvaluateAsync<double>("() => window.devicePixelRatio");
        return PhoneScreen.TapPoint(cssX, cssY, ratio, await WebViewPlaceAsync(cancellationToken));
    }

    /// <summary>A real finger tap at a point of the page (CSS pixels).</summary>
    public async Task TapPointAsync(double cssX, double cssY, CancellationToken cancellationToken)
    {
        var (x, y) = await ScreenPointAsync(cssX, cssY, cancellationToken);
        await _adb.RunAsync(["shell", "input", "tap", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)], cancellationToken);
    }

    /// <summary>
    /// Two real taps one after the other in ONE adb call (<c>input tap x y; input tap x y</c>). Every <c>input</c> command starts a Java
    /// process on the phone (about 0.2 s), so the gap between the two taps may be too long for a double tap: the check reads the real gap
    /// inside the page (task 3.3f-1).
    /// </summary>
    public async Task TwoTapsPointAsync(double cssX, double cssY, CancellationToken cancellationToken)
    {
        var (x, y) = await ScreenPointAsync(cssX, cssY, cancellationToken);
        var tap = FormattableString.Invariant($"input tap {x} {y}");
        await _adb.RunAsync(["shell", $"{tap}; {tap}"], cancellationToken);
    }

    /// <summary>A real finger swipe between two points of the page (CSS pixels): <c>adb shell input swipe</c>.</summary>
    public async Task SwipePointsAsync(double fromX, double fromY, double toX, double toY, int durationMs, CancellationToken cancellationToken)
    {
        var from = await ScreenPointAsync(fromX, fromY, cancellationToken);
        var to = await ScreenPointAsync(toX, toY, cancellationToken);
        await _adb.RunAsync(PhoneInput.SwipeArguments(from.X, from.Y, to.X, to.Y, durationMs), cancellationToken);
    }

    /// <summary>
    /// One step of a real finger that stays on the screen (task 3.3e): <c>DOWN</c>, <c>MOVE</c> or <c>UP</c> at a point of the page
    /// (CSS pixels). The page can be looked at between two steps.
    /// </summary>
    public async Task FingerAsync(string action, double cssX, double cssY, CancellationToken cancellationToken)
    {
        var (x, y) = await ScreenPointAsync(cssX, cssY, cancellationToken);
        await _adb.RunAsync(PhoneInput.MotionEventArguments(action, x, y), cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_forwardRemoved)
        {
            return;
        }

        _forwardRemoved = true;
        try
        {
            await _browser.CloseAsync();
        }
        catch (PlaywrightException)
        {
            // The app is already gone: nothing left to close.
        }

        if (_relay is not null)
        {
            await _relay.DisposeAsync();
        }

        await _adb.RunAsync(["forward", "--remove", $"tcp:{_port}"], CancellationToken.None);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }
}

/// <summary>An element of the page: CSS pixels, the pixel ratio, and where the WebView is on the screen.</summary>
public sealed record PageElementPlace(double Left, double Top, double Width, double Height, double PixelRatio, ScreenRect WebView)
{
    /// <summary>The top edge of the element on the phone screen, in real pixels.</summary>
    public int ScreenTop => (int)Math.Round((Top * PixelRatio) + WebView.Top);
}
