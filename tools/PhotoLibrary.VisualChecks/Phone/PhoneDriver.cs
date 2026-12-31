using System.Diagnostics;
using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Checks;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Everything a phone check does to the app, in one place: start and stop it, look into its page (Playwright over the WebView
/// debug socket), and act on it with REAL fingers and keys (adb). Used by check 3.3. (Check 3.2 has the same helpers inside its own
/// class; they are not shared on purpose, so a change here cannot break a check that already passes.)
/// </summary>
public sealed class PhoneDriver(CheckRun run, Adb adb, PhoneApp app, DevCredentials credentials, CancellationToken token)
{
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(20);

    private readonly List<int> _links = [];
    private PhoneWebView? _view;

    public CheckRun Run => run;

    public Adb Adb => adb;

    public PhoneApp App => app;

    public CancellationToken Token => token;

    public IPage Page => _view!.Page;

    public PhoneWebView View => _view!;

    public bool HasPage => _view is not null;

    /// <summary>Every console message of the app's page that mentions "Mixed Content" (a picture from http inside the https page).</summary>
    public List<string> MixedContentMessages { get; } = [];

    /// <summary>Every console message the app's page printed at the level "error" or "warning", for the report.</summary>
    public IReadOnlyList<string> ConsoleProblems => [.. TimedConsoleProblems.Select(problem => problem.Line)];

    /// <summary>The same messages with their times (check 4.9 Part B: was the server stopped on purpose just then?).</summary>
    public IReadOnlyList<ConsoleProblem> TimedConsoleProblems
    {
        get
        {
            lock (_consoleProblems)
            {
                return [.. _consoleProblems];
            }
        }
    }

    private readonly List<ConsoleProblem> _consoleProblems = [];

    // ---- links between the phone and this computer (adb reverse) ----

    public async Task LinkAsync(int phonePort, int pcPort)
    {
        await app.ReverseAsync(phonePort, pcPort, token);
        if (!_links.Contains(phonePort))
        {
            _links.Add(phonePort);
        }
    }

    public async Task UnlinkAsync(int phonePort)
    {
        await app.RemoveReverseAsync(phonePort, token);
        _links.Remove(phonePort);
    }

    public IReadOnlyList<int> Links => _links;

    // ---- starting and stopping ----

    public async Task StopAndClearAsync()
    {
        await CloseViewAsync();
        await app.StopAsync(token);
        await app.ClearSavedSettingsAsync(token);
    }

    /// <summary>
    /// Starts the app like a launcher tap and connects to its page. <paramref name="limit"/> is the time for each of the two waits (the process,
    /// then the page); the default is 20 s. Check 3.R gives more right after a camera or navigation change (task 3.Rc-1).
    /// </summary>
    public async Task StartAppAsync(TimeSpan? limit = null)
    {
        var clock = Stopwatch.StartNew();
        await app.StartAsync(token);
        var pid = await PhoneAppCheck.WaitForProcessAsync(app, token, limit)
            ?? throw new VisualCheckException($"The app did not start (no process after {clock.Elapsed.TotalSeconds:0} s).");
        await ConnectViewAsync(pid, limit);
        run.Note($"app started ({clock.Elapsed.TotalSeconds:0.0} s)");
    }

    public async Task RestartAppAsync()
    {
        await CloseViewAsync();
        await app.StopAsync(token);
        await StartAppAsync();
    }

    // Playwright looks into the page of the process that already runs (used after the app came back from the background).
    public async Task ReconnectViewAsync()
    {
        await CloseViewAsync();
        var pid = await app.ProcessIdAsync(token) ?? throw new VisualCheckException("The app is not running.");
        await ConnectViewAsync(pid);
    }

    /// <summary>True when the check started the emulator cold for this run (check 3.R): the debug link then gets 60 s (gate 4.5a).</summary>
    public bool AfterColdStart { get; set; }

    private async Task ConnectViewAsync(int pid, TimeSpan? limit = null)
    {
        _view = await PhoneAppCheck.ConnectAsync(run, adb, pid, token, Emulator.DebugLinkLimit(AfterColdStart, limit))
            ?? throw new VisualCheckException("The check cannot look into the app's page.");
        Page.Console += (_, message) =>
        {
            if (message.Text.Contains("Mixed Content", StringComparison.OrdinalIgnoreCase))
            {
                MixedContentMessages.Add(message.Text);
            }

            if (message.Type is "error" or "warning")
            {
                lock (_consoleProblems)
                {
                    _consoleProblems.Add(new ConsoleProblem(DateTime.UtcNow, message.Type, message.Text));
                }
            }
        };
    }

    public async Task CloseViewAsync()
    {
        if (_view is not null)
        {
            await _view.DisposeAsync();
            _view = null;
        }
    }

    // ---- looking ----

    public Task<bool> WaitAsync(string testId, int seconds = 20) =>
        PhoneAppCheck.TryWaitAsync(Page, $"document.querySelector('[data-testid={testId}]') !== null", TimeSpan.FromSeconds(seconds));

    public Task<bool> WaitConditionAsync(string condition, TimeSpan? timeout = null) =>
        PhoneAppCheck.TryWaitAsync(Page, condition, timeout ?? TimeSpan.FromSeconds(15));

    public Task<string> TextAsync(string testId) => PhoneAppCheck.Text(Page, testId);

    public Task<bool> ExistsAsync(string testId) => Page.EvaluateAsync<bool>($"() => document.querySelector('[data-testid={testId}]') !== null");

    /// <summary>
    /// Page screenshot plus whole-screen screenshot. A page screenshot can wait for a frame that the WebView does not draw
    /// (for example right after the app came back from the background): then only the whole-screen picture is kept,
    /// and the step is not failed because of a picture.
    /// </summary>
    public async Task ShotAsync(string name)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            await PageShotAsync($"{name}-page.png").WaitAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or PlaywrightException)
        {
            token.ThrowIfCancellationRequested();
            run.Note($"the page screenshot {name}-page.png could not be taken ({ex.GetType().Name}); only the whole-screen picture is saved");
        }

        await run.SaveFileAsync($"{name}-screen.png", await adb.ScreenshotAsync(token), token);
    }

    /// <summary>
    /// The picture of the page, taken with the DevTools command <c>Page.captureScreenshot</c> itself. Playwright's <c>page.screenshot</c>
    /// briefly sets a viewport of its own, and on a phone whose page height is not a whole number of CSS pixels (the Oppo: 716.67) that
    /// is a different size by 1 px: a REAL resize, so the viewer (rightly) reset its zoom after every picture. This command changes nothing.
    /// </summary>
    private async Task PageShotAsync(string fileName)
    {
        var cdp = await Page.Context.NewCDPSessionAsync(Page);
        try
        {
            var answer = await cdp.SendAsync("Page.captureScreenshot", new Dictionary<string, object> { ["format"] = "png" });
            var data = answer?.GetProperty("data").GetString() ?? throw new VisualCheckException("The page did not give a screenshot.");
            await run.SaveFileAsync(fileName, Convert.FromBase64String(data), token);
        }
        finally
        {
            await cdp.DetachAsync();
        }
    }

    // ---- acting ----

    /// <summary>
    /// A real finger tap. When another app's window covers the app (a "Save password?" sheet: on the Oppo it comes a little late, after
    /// the check moved on), the WebView is not in the screen dump: close that window like a person would, and tap again once.
    /// </summary>
    public async Task TapAsync(string selector)
    {
        try
        {
            await _view!.TapAsync(selector, token);
        }
        catch (WebViewNotOnScreenException)
        {
            await CloseOtherWindowAsync("before-tap");
            await _view!.TapAsync(selector, token);
        }
    }

    /// <summary>A real finger tap at a point of the page (CSS pixels).</summary>
    public Task TapPointAsync(double cssX, double cssY) => _view!.TapPointAsync(cssX, cssY, token);

    /// <summary>Two real taps in one adb call (the gap is about 0.2 s or more; read it in the page).</summary>
    public Task TwoTapsPointAsync(double cssX, double cssY) => _view!.TwoTapsPointAsync(cssX, cssY, token);

    public Task SwipeAsync(double fromX, double fromY, double toX, double toY, int durationMs) =>
        _view!.SwipePointsAsync(fromX, fromY, toX, toY, durationMs, token);

    /// <summary>A finger goes down, moves or lifts at a point of the page (CSS pixels) and stays there until the next call (task 3.3e).</summary>
    public Task FingerAsync(string action, double cssX, double cssY) => _view!.FingerAsync(action, cssX, cssY, token);

    /// <summary>A real key press (a keyboard connected to the phone), for example <see cref="PhoneInput.DpadRightKeyCode"/>.</summary>
    public Task PressKeyAsync(int keyCode) => adb.RunAsync(PhoneInput.KeyEventArguments(keyCode), token);

    /// <summary>The phone's real Back key, then a moment for the page to answer.</summary>
    public async Task BackAsync(int settleMs = 700)
    {
        await app.PressBackAsync(token);
        await Task.Delay(settleMs, token);
    }

    /// <summary>
    /// A real finger tap on the field, a few Delete keys to empty it, the text with the phone's keyboard, then the keyboard
    /// is closed (only when it is open: Back on a closed keyboard would act on the app).
    /// </summary>
    public async Task TypeAsync(string selector, string text)
    {
        await TapAsync(selector);
        await Task.Delay(800, token);
        var length = await Page.EvalOnSelectorAsync<int>(selector, "e => e.value.length");
        await app.PressKeysAsync(["KEYCODE_MOVE_END", .. Enumerable.Repeat("KEYCODE_DEL", length + 2)], token);
        await app.TypeTextAsync(text, token);
        await Task.Delay(400, token);
        if (await app.KeyboardShownAsync(token))
        {
            await app.PressKeysAsync(["KEYCODE_BACK"], token);
            await Task.Delay(700, token);
        }

        var typed = await Page.EvalOnSelectorAsync<string>(selector, "e => e.value");
        var field = selector.Split('=').Last().TrimEnd(']');
        var shown = text == credentials.UserName ? "(the dev user name)" : text;
        run.Check(typed == text, $"Typed on the phone's keyboard into {field}: \"{(typed == text ? shown : "something else")}\"");
    }

    /// <summary>Fills the password field through the page (the password never goes through adb or the keyboard), then closes the keyboard.</summary>
    public async Task FillPasswordAsync(string password)
    {
        await Page.FillAsync("#login-password", password);
        await Task.Delay(500, token);
        if (await app.KeyboardShownAsync(token))
        {
            await app.PressKeysAsync(["KEYCODE_BACK"], token);
            await Task.Delay(700, token);
        }
    }

    /// <summary>A password manager (Samsung Pass, Google) may show "Save password?" over the app: say so, and close it.</summary>
    public async Task CloseOtherWindowAsync(string shot)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await Task.Delay(2500, token);
            var package = await app.FocusedPackageAsync(token);
            if (package is null || package == PhoneApp.PackageId)
            {
                continue;
            }

            if (await NotRespondingBox.PressWaitAsync(adb.RunAsync, token) is { } hung)
            {
                run.Note($"\"{hung} isn't responding\" was in front of the app: pressed Wait");
                if (await app.FocusedPackageAsync(token) == PhoneApp.PackageId)
                {
                    return;
                }
            }

            run.Note($"a window of {package} is in front of the app (a password manager's \"Save password?\" sheet): closing it with Back");
            await run.SaveFileAsync($"{shot}-other-window-screen.png", await adb.ScreenshotAsync(token), token);
            await app.PressKeysAsync(["KEYCODE_BACK"], token);
            await Task.Delay(1000, token);
            run.Check(await app.FocusedPackageAsync(token) == PhoneApp.PackageId, "The other window was closed and the app is in front again");
            return;
        }
    }

    /// <summary>Types the dev user name with the phone keyboard, fills the password through the page, and taps the login button.</summary>
    public async Task LogInAsync()
    {
        await TypeAsync("#login-user-name", credentials.UserName);
        await FillPasswordAsync(credentials.Password);
        await TapAsync("form.login-form button[type=submit]");
    }

    /// <summary>Taps a tab of the bottom bar with a real finger and waits until its page is there.</summary>
    public async Task<bool> OpenTabAsync(string tab)
    {
        var (testId, waitFor) = tab switch
        {
            "photos" => ("tab-photos", "document.querySelector('[data-testid=timeline]') !== null"),
            "trash" => ("tab-trash", "document.querySelector('[data-testid=trash-grid]') !== null || document.querySelector('[data-testid=trash-is-empty]') !== null"),
            "backup" => ("tab-backup", "document.querySelector('[data-testid=backup-page]') !== null"),
            _ => ("tab-settings", "document.querySelector('[data-testid=home-title]') !== null"),
        };
        await TapAsync($"[data-testid={testId}]");
        return await WaitConditionAsync(waitFor);
    }

    // ---- looking at the screen ----

    /// <summary>The page's path after the app's address, with the #fragment, for example <c>trash</c> or <c>#viewer</c>.</summary>
    public Task<string> RelativeAddressAsync() =>
        Page.EvaluateAsync<string>("() => location.pathname.replace(/^\\//, '') + location.hash");

    public Task<double> ScrollYAsync() => Page.EvaluateAsync<double>("() => window.scrollY");

    /// <summary>"The Back key would go to an earlier entry" (the Navigation API of the WebView). False = the history is one entry long.</summary>
    public Task<bool> CanGoBackAsync() => Page.EvaluateAsync<bool>("() => navigation.canGoBack");
}
