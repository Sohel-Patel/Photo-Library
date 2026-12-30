using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.Rb, the web part: the web app at ten window sizes (phones upright and on their side with touch, tablets, laptops, a big
/// screen), at "browser zoom 200 %" and with a bigger default text size of the browser. It opens every screen of the web app (the setup
/// wizard on a temporary empty server, Login, Photos, the viewer, Trash and its questions) and applies the same rules as check 3.R: R1 off the
/// screen, R2 cut off, R3 overlap, R4 no extra top space, R7 tap targets. It only REPORTS (<c>report-web.md</c>); the app is not changed.
/// <c>PL_CHECK_3R_REPORT_ONLY=1</c> makes problems not count as failed steps.
/// <para>
/// Own small library on a <see cref="CopyServer"/> (prefix <c>3.R-</c>; <c>.devdata</c> is never opened), headless Google Chrome through Playwright
/// (the built-in browser pane and Claude in Chrome are not reachable from this tool). Browser zoom 200 % is made as a window of half the width
/// with a pixel ratio of 2, which gives the page the same CSS pixels. The browser's own text size is set with the DevTools command
/// <c>Page.setFontSizes</c> (checked first: a plain page must really show 24 px).
/// </para>
/// R7 is a FAILURE on the touch sizes only; on mouse sizes a small target is a warning (nobody taps a laptop screen with a thumb).
/// </summary>
public sealed class ScreenFitWebCheck : IVisualCheck
{
    private const string ServerName = "Web PC";

    private static readonly (string Name, int Width, int Height, bool Touch, float Scale)[] Sizes =
    [
        ("320x568", 320, 568, true, 1),
        ("360x640", 360, 640, true, 1),
        ("390x844", 390, 844, true, 1),
        ("412x915", 412, 915, true, 1),
        ("568x320", 568, 320, true, 1),
        ("844x390", 844, 390, true, 1),
        ("768x1024", 768, 1024, false, 1),
        ("1024x768", 1024, 768, false, 1),
        ("1280x800", 1280, 800, false, 1),
        ("1920x1080", 1920, 1080, false, 1),
        ("zoom-200", 640, 400, false, 2),
    ];

    // The viewer title is the only text that is meant to end in "..." in the web app too; the server name in the top bar as well.
    private static readonly string[] EllipsisAllowed = ["viewer-date", "server-name"];

    public string Name => "3.R-web";

    public string Description =>
        "The web app at 10 window sizes + zoom 200 % + bigger text: wizard, login, photos, viewer, trash, questions; rules R1-R4, R7; report-web.md";

    public bool NeedsLogin => false;

    private CheckRun _run = null!;
    private CancellationToken _token;
    private ScreenFitReport _report = null!;
    private ScreenFitLibrary _library = null!;
    private DevCredentials _credentials = null!;
    private string _repoRoot = "";
    private bool _reportOnly;
    private string _sizeName = "";
    private int _step;
    private bool _touch;
    private bool _fontsWork;
    private int _sizeNumber;
    private int _sizeCount;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    private void Progress(string name)
    {
        _sizeNumber++;
        Console.WriteLine($"PROGRESS {name}: size {_sizeNumber} of {_sizeCount}, {_clock.Elapsed.TotalMinutes:0.0} min so far");
    }

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out var credentials, out var credentialsError))
        {
            throw new VisualCheckException(credentialsError);
        }

        _run = run;
        _credentials = credentials!;
        _token = cancellationToken;
        _repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        _reportOnly = Environment.GetEnvironmentVariable("PL_CHECK_3R_REPORT_ONLY") == "1";
        _report = new ScreenFitReport("Check 3.R-web: the web app on every window size");

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        var only = Environment.GetEnvironmentVariable("PL_CHECK_3R_PROFILES");
        var sizes = string.IsNullOrWhiteSpace(only)
            ? Sizes.ToList()
            : Sizes.Where(size => only.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(size.Name, StringComparer.OrdinalIgnoreCase)).ToList();

        var ffmpeg = FfmpegTools.FindOnPath();
        if (ffmpeg is null)
        {
            _report.Skipped("No FFmpeg on the PATH: the library has no video, so the viewer is not seen with a video.");
        }

        try
        {
            _library = await ScreenFitLibrary.CreateAsync(run, _repoRoot, _credentials, ServerName, ffmpeg, cancellationToken,
                "--HttpsPort", PublishedServer.FindFreePort().ToString(System.Globalization.CultureInfo.InvariantCulture)); // the Users page: the switch can be used
            await _library.FillTrashAsync();
            _fontsWork = await BrowserTextSizeWorksAsync();
            if (!_fontsWork)
            {
                _report.Skipped("The browser's text size cannot be set with Page.setFontSizes in this Chrome: the \"bigger text\" sizes were not run.");
            }

            _sizeCount = sizes.Count + (string.IsNullOrWhiteSpace(only) ? 2 + 4 + 4 : 0); // + the two text sizes + the wizard at four sizes + "library not found" at four sizes
            foreach (var size in sizes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RunSizeAsync(size.Name, size.Width, size.Height, size.Touch, size.Scale, fontPx: 0);
            }

            if (_fontsWork && string.IsNullOrWhiteSpace(only))
            {
                await RunSizeAsync("text-24px", 1280, 800, false, 1, fontPx: 24);
                await RunSizeAsync("text-32px-phone", 390, 844, true, 1, fontPx: 32);
            }

            await WizardScreensAsync(string.IsNullOrWhiteSpace(only));
            if (string.IsNullOrWhiteSpace(only))
            {
                await LibraryNotFoundScreensAsync();
            }
        }
        finally
        {
            await _library.DisposeAsync();
        }

        var file = Path.Combine(run.OutputFolder, "report-web.md");
        await File.WriteAllTextAsync(file, _report.ToMarkdown(
            "Browser: headless Google Chrome (Playwright). The app was NOT changed. Rules: R1 not off the screen, R2 not cut off, R3 nothing overlaps, R4 no extra top space, "
            + "R7 tap targets 44 x 44 (failure on touch sizes only; a warning on mouse sizes), R8 the page follows the browser's text size. Screenshots are in the folder of each window size."), CancellationToken.None);
        run.Note($"report: {file}");
        run.Note($"found {_report.ProblemCount} problem(s) and {_report.WarningCount} warning(s) on {_report.ScreensMeasured} screen(s)");
        foreach (var line in _report.ConsoleLines().Distinct().Take(400))
        {
            Console.WriteLine($"PROBLEM {line}");
        }

        if (!_reportOnly)
        {
            run.Check(_report.ProblemCount == 0, $"No layout problems ({_report.ProblemCount} found; see report-web.md)");
        }

        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "No temp copy is left behind");
    }

    // =====================================================================================================================

    private async Task<bool> BrowserTextSizeWorksAsync()
    {
        var page = await _run.NewPageAsync();
        try
        {
            await SetBrowserFontAsync(page, 24);
            await page.SetContentAsync("<html><body><p id=p style='font-size:medium'>x</p></body></html>");
            var px = await page.EvaluateAsync<double>("() => parseFloat(getComputedStyle(document.getElementById('p')).fontSize)");
            _run.Check(Math.Abs(px - 24) < 0.5, $"The browser's default text size can be set (Page.setFontSizes): a plain page shows {px:0} px (24 expected)");
            return Math.Abs(px - 24) < 0.5;
        }
        catch (PlaywrightException ex)
        {
            _run.Note($"Page.setFontSizes is not available: {ex.Message.Split('\n')[0]}");
            return false;
        }
    }

    private static async Task SetBrowserFontAsync(IPage page, int px)
    {
        var cdp = await page.Context.NewCDPSessionAsync(page);
        await cdp.SendAsync("Page.setFontSizes", new Dictionary<string, object> { ["fontSizes"] = new Dictionary<string, object> { ["standard"] = px, ["fixed"] = 13 } });
    }

    private string Folder => Path.Combine(_run.OutputFolder, _sizeName);

    private async Task MeasureAsync(IPage page, string screen, bool expectFontPx = false, int fontPx = 0)
    {
        await Task.Delay(500, _token);
        var shot = $"{++_step:D2}-{screen}.png";
        Directory.CreateDirectory(Folder);
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(Folder, shot) });
        var relative = Path.Combine(_sizeName, shot);
        _report.Measured("web", _sizeName, screen);

        PageProbe probe;
        try
        {
            probe = await PageProbeScript.MeasureAsync(page);
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException or System.Text.Json.JsonException)
        {
            _report.Add("web", _sizeName, screen, [new LayoutProblem("R0", "The page could not be measured", ex.Message.Split('\n')[0])], null);
            return;
        }

        var problems = new List<LayoutProblem>();
        problems.AddRange(LayoutRules.OffScreen(probe));
        problems.AddRange(LayoutRules.CutOff(probe, EllipsisAllowed));
        problems.AddRange(LayoutRules.Overlaps(probe));
        problems.AddRange(LayoutRules.LastItemAboveBar(probe));
        problems.AddRange(LayoutRules.ExtraTopSpace(probe, 0, 0, probe.PixelRatio));

        var (small, warnings) = LayoutRules.TooSmall(probe);
        if (_touch)
        {
            problems.AddRange(small);
        }
        else
        {
            // A mouse does not need a thumb-sized target: only a warning.
            _report.Add("web", _sizeName, screen, small.Select(p => new LayoutProblem(p.Rule, p.Title, p.Detail)), relative, warning: true);
        }

        _report.Add("web", _sizeName, screen, warnings, relative, warning: true);

        if (expectFontPx && fontPx > 0 && Math.Abs(probe.HtmlFontPx - fontPx) > 0.5)
        {
            problems.Add(new LayoutProblem("R8", "The page ignores the browser's text size",
                $"the browser's default text is {fontPx} px but the page's text base (html font-size) is {probe.HtmlFontPx:0.#} px: a fixed size in the CSS"));
        }

        _report.Add("web", _sizeName, screen, problems, relative);
        if (problems.Count > 0)
        {
            _run.Note($"{_sizeName} / {screen}: {problems.Count} problem(s)");
        }
    }

    private void Reach(string screen, string why)
    {
        _run.Note($"{_sizeName}: could not reach \"{screen}\": {why}");
        _report.Add("web", _sizeName, screen, [new LayoutProblem("R0", $"The check could not reach the screen \"{screen}\"", why)], null);
    }

    private async Task<bool> TryAsync(string screen, Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            Reach(screen, ex.Message.Split('\n')[0]);
            return false;
        }
    }

    private const int Wait = 15_000;

    private static LocatorWaitForOptions Opts => new() { Timeout = Wait };

    private async Task RunSizeAsync(string name, int width, int height, bool touch, float scale, int fontPx)
    {
        _sizeName = name;
        _step = 0;
        _touch = touch;
        Progress(name);
        _run.Note($"==== {name}: {width} x {height} CSS px, pixel ratio {scale}, {(touch ? "touch" : "mouse")}{(fontPx > 0 ? $", browser text {fontPx} px" : "")} ====");
        var page = await _run.NewPageAsync(width, height, touch, scale);
        if (fontPx > 0)
        {
            await SetBrowserFontAsync(page, fontPx);
        }

        _run.ExpectErrorAnswer("/api/v1/auth/login", 401);
        var font = fontPx > 0;

        // ---- Login ----
        await page.GotoAsync(_library.Server.Address.AbsoluteUri + "login");
        if (!await TryAsync("login", () => page.Locator("#login-user-name").WaitForAsync(Opts)))
        {
            return;
        }

        await MeasureAsync(page, "login", expectFontPx: font, fontPx: fontPx);
        await TryAsync("login-error", async () =>
        {
            await page.Locator("form.login-form button[type=submit]").ClickAsync();
            await page.Locator(".login-form [role=alert]").WaitForAsync(Opts);
        });
        await MeasureAsync(page, "login-error");

        // ---- log in, Photos ----
        if (!await TryAsync("photos-top", async () =>
        {
            await page.Locator("#login-user-name").FillAsync(_credentials.UserName);
            await page.Locator("#login-password").FillAsync(_credentials.Password);
            await page.Locator("form.login-form button[type=submit]").ClickAsync();
            await page.Locator("[data-testid=timeline]").WaitForAsync(Opts);
            await page.Locator("[data-testid=cell]").First.WaitForAsync(Opts);
        }))
        {
            return;
        }

        await WaitImagesAsync(page);
        await MeasureAsync(page, "photos-top");
        await PageProbeScript.ScrollToEndAsync(page);
        await WaitImagesAsync(page);
        await MeasureAsync(page, "photos-end");
        await SelectionScreensAsync(page);

        // ---- the viewer (the last photo: the one with the very long file name) ----
        if (await TryAsync("viewer-photo", async () =>
        {
            await page.Locator("[data-testid=cell]").Last.ClickAsync();
            await page.Locator("[data-testid=viewer]").WaitForAsync(Opts);
            await page.Locator("[data-testid=viewer-preview].loaded").WaitForAsync(Opts);
        }))
        {
            await MeasureAsync(page, "viewer-photo");
            if (await TryAsync("viewer-bar-hidden", async () =>
            {
                var middle = await page.Locator("[data-testid=viewer-zoom]").BoundingBoxAsync() ?? throw new PlaywrightException("no zoom box");
                await page.Mouse.ClickAsync(middle.X + (middle.Width / 2), middle.Y + (middle.Height / 2));
                await page.WaitForFunctionAsync("() => document.querySelector('[data-testid=viewer]').dataset.controlsHidden === 'true'", null, new PageWaitForFunctionOptions { Timeout = 5000 });
            }))
            {
                await MeasureAsync(page, "viewer-bar-hidden");
                await TryAsync("viewer-bar-shown-again", async () =>
                {
                    var middle = await page.Locator("[data-testid=viewer-zoom]").BoundingBoxAsync() ?? throw new PlaywrightException("no zoom box");
                    await page.Mouse.ClickAsync(middle.X + (middle.Width / 2), middle.Y + (middle.Height / 2));
                    await page.WaitForFunctionAsync("() => document.querySelector('[data-testid=viewer]').dataset.controlsHidden === 'false'", null, new PageWaitForFunctionOptions { Timeout = 5000 });
                });
            }

            if (await TryAsync("viewer-zoomed", async () =>
            {
                var middle = await page.Locator("[data-testid=viewer-zoom]").BoundingBoxAsync() ?? throw new PlaywrightException("no zoom box");
                await page.Mouse.DblClickAsync(middle.X + (middle.Width / 2), middle.Y + (middle.Height / 2));
                await Task.Delay(1200, _token);
            }))
            {
                await MeasureAsync(page, "viewer-zoomed");
                await TryAsync("viewer-zoomed-out", async () =>
                {
                    var middle = await page.Locator("[data-testid=viewer-zoom]").BoundingBoxAsync() ?? throw new PlaywrightException("no zoom box");
                    await page.Mouse.DblClickAsync(middle.X + (middle.Width / 2), middle.Y + (middle.Height / 2));
                    await Task.Delay(800, _token);
                });
            }

            if (await TryAsync("question-move-to-trash", async () =>
            {
                await page.Locator("[data-testid=viewer-delete]").ClickAsync();
                await page.Locator("[data-testid=confirm-dialog]").WaitForAsync(Opts);
            }))
            {
                await MeasureAsync(page, "question-move-to-trash");
                await TryAsync("question-move-to-trash-cancel", async () =>
                {
                    await page.Locator("[data-testid=confirm-cancel]").ClickAsync();
                    await page.Locator("[data-testid=confirm-dialog]").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = Wait });
                });
            }

            await TryAsync("viewer-close", async () =>
            {
                await page.Locator("[data-testid=viewer-close]").ClickAsync();
                await page.Locator("[data-testid=viewer]").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = Wait });
            });
        }

        // ---- a video ----
        if (_library.HasVideo)
        {
            await PageProbeScript.ScrollToTopAsync(page);
            if (await TryAsync("viewer-video", async () =>
            {
                await page.Locator("[data-testid=cell-video-poster], [data-testid=cell-video]").First.ClickAsync();
                await page.Locator("[data-testid=viewer-video]").WaitForAsync(Opts);
                await Task.Delay(800, _token);
            }))
            {
                await MeasureAsync(page, "viewer-video");
                await TryAsync("viewer-video-close", async () =>
                {
                    await page.Locator("[data-testid=viewer-close]").ClickAsync();
                    await page.Locator("[data-testid=viewer]").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = Wait });
                });
            }
        }

        // ---- Trash ----
        if (await TryAsync("trash-top", async () =>
        {
            await page.Locator("[data-testid=nav-trash]").ClickAsync();
            await page.Locator("[data-testid=trash-grid]").WaitForAsync(Opts);
        }))
        {
            await WaitImagesAsync(page);
            await MeasureAsync(page, "trash-top");
            await PageProbeScript.ScrollToEndAsync(page);
            await MeasureAsync(page, "trash-end");

            if (await TryAsync("question-delete-forever", async () =>
            {
                await page.Locator("[data-testid=trash-delete-forever]").First.ClickAsync();
                await page.Locator("[data-testid=confirm-dialog]").WaitForAsync(Opts);
            }))
            {
                await MeasureAsync(page, "question-delete-forever");
                await CancelAsync(page, "question-delete-forever-cancel");
            }

            if (await TryAsync("question-empty-trash", async () =>
            {
                await PageProbeScript.ScrollToTopAsync(page);
                await page.Locator("[data-testid=trash-empty]").ClickAsync();
                await page.Locator("[data-testid=confirm-dialog]").WaitForAsync(Opts);
            }))
            {
                await MeasureAsync(page, "question-empty-trash");
                await CancelAsync(page, "question-empty-trash-cancel");
            }

            // The empty Trash page: bring the items back through the server, look, and fill the trash again.
            await _library.EmptyTrashByRestoringAsync();
            if (await TryAsync("trash-empty", async () =>
            {
                await page.Locator("[data-testid=nav-photos]").ClickAsync();
                await page.Locator("[data-testid=timeline]").WaitForAsync(Opts);
                await page.Locator("[data-testid=nav-trash]").ClickAsync();
                await page.Locator("[data-testid=trash-is-empty]").WaitForAsync(Opts);
            }))
            {
                await MeasureAsync(page, "trash-empty");
            }

            await _library.FillTrashAsync();
        }

        // ---- Connect a phone (task 3.5b) ----
        if (await TryAsync("connect-phone", async () =>
        {
            await page.Locator("[data-testid=nav-connect-phone]").ClickAsync();
            await page.Locator("[data-testid=show-qr]").WaitForAsync(Opts);
        }))
        {
            await MeasureAsync(page, "connect-phone");
            if (await TryAsync("connect-phone-qr", async () =>
            {
                await page.Locator("[data-testid=show-qr]").ClickAsync();
                await page.Locator("[data-testid=pairing-qr]").WaitForAsync(Opts);
                await page.WaitForFunctionAsync("() => { const i = document.querySelector('[data-testid=pairing-qr]'); return i && i.complete && i.naturalWidth > 0; }");
            }))
            {
                await MeasureAsync(page, "connect-phone-qr");
                await PageProbeScript.ScrollToEndAsync(page);
                await MeasureAsync(page, "connect-phone-qr-end");
            }

            // Leave the page (the code is cancelled), then the page a phone's camera app opens ("/pair": no login needed).
            await page.Locator("[data-testid=nav-photos]").ClickAsync();
        }

        if (await TryAsync("pair-page", async () =>
        {
            await page.GotoAsync(_library.Server.Address.AbsoluteUri + "pair#v=1&id=00000000000000000000000000000001&code=AAAAAAAAAAAAAAAAAAAAAA");
            await page.Locator("[data-testid=pair-instructions]").WaitForAsync(Opts);
        }))
        {
            await MeasureAsync(page, "pair-page");
        }

        await AdminScreensAsync(width, height, touch, scale, fontPx);
    }

    /// <summary>
    /// Selecting many photos (task 5.1h): the bar with the month titles as checkboxes, the sentence about the limit, the end of the page, the question,
    /// and the message with Undo. What is deleted is brought back.
    /// </summary>
    private async Task SelectionScreensAsync(IPage page)
    {
        async Task SelectFirstPhotoAsync()
        {
            await PageProbeScript.ScrollToTopAsync(page);
            await page.GetByTestId("select-button").ClickAsync();
            await page.Locator("[data-asset]").First.ClickAsync();
            await page.WaitForFunctionAsync("() => document.querySelector('[data-testid=selection-count]')?.textContent === '1 selected'", null, new PageWaitForFunctionOptions { Timeout = Wait });
        }

        if (!await TryAsync("selection-bar", SelectFirstPhotoAsync))
        {
            return;
        }

        await MeasureAsync(page, "selection-bar");
        if (await TryAsync("selection-limit", async () =>
        {
            var count = await SelectionScreens.SelectUpToTheLimitAsync(page);
            var note = await page.GetByTestId("selection-note").InnerTextAsync();
            if (count != "51 selected" || (_library.HasVideo && note.Length == 0))
            {
                throw new PlaywrightException($"the bar says \"{count}\" and \"{note}\"");
            }
        }))
        {
            await MeasureAsync(page, "selection-limit");
            await PageProbeScript.ScrollToEndAsync(page);
            await WaitImagesAsync(page);
            await MeasureAsync(page, "selection-end");
            if (await TryAsync("question-move-many", async () =>
            {
                await page.GetByTestId("selection-delete").ClickAsync();
                await page.GetByTestId("confirm-dialog").WaitForAsync(Opts);
            }))
            {
                await MeasureAsync(page, "question-move-many");
                await CancelAsync(page, "question-move-many-cancel");
            }
        }

        if (!await TryAsync("selection-again", async () =>
        {
            await page.GetByTestId("selection-cancel").ClickAsync();
            await SelectFirstPhotoAsync();
        }))
        {
            return;
        }

        var photo = Guid.Parse((await page.Locator(".cell.selected").First.GetAttributeAsync("data-asset"))!);
        var back = false;
        if (await TryAsync("undo-message", async () =>
        {
            await page.GetByTestId("selection-delete").ClickAsync();
            await page.GetByTestId("undo-button").WaitForAsync(Opts);
            await SelectionScreens.HoldMessageAsync(page);
        }))
        {
            await MeasureAsync(page, "undo-message");
            back = await TryAsync("undo-done", async () =>
            {
                await page.GetByTestId("undo-button").ClickAsync();
                await page.WaitForFunctionAsync("() => document.querySelector('[data-testid=undo-text]')?.textContent === '1 item is back.'", null, new PageWaitForFunctionOptions { Timeout = Wait });
            });
        }

        if (!back)
        {
            await _library.Api.RestoreAsync(photo, _token); // the other screens need the whole library
        }

        // Another page and back: the message is gone.
        await TryAsync("photos-after-selection", async () =>
        {
            await page.GetByTestId("nav-trash").ClickAsync();
            await page.GetByTestId("trash-grid").WaitForAsync(Opts);
            await page.GetByTestId("nav-photos").ClickAsync();
            await page.Locator("[data-asset]").First.WaitForAsync(Opts);
            await PageProbeScript.ScrollToEndAsync(page);
            await WaitImagesAsync(page);
        });
    }

    /// <summary>
    /// The admin's own pages (task 4.6f, gate 4.6j): Users, Invites (with a QR code), Report, Password, and the "/invite" page a phone's
    /// camera app opens. The admin logs in on a fresh browser window (the member of the photo screens stays out of it).
    /// </summary>
    private async Task AdminScreensAsync(int width, int height, bool touch, float scale, int fontPx)
    {
        var admin = _library.AdminCredentials;
        var page = await _run.NewPageAsync(width, height, touch, scale);
        if (fontPx > 0)
        {
            await SetBrowserFontAsync(page, fontPx);
        }

        if (!await TryAsync("admin-users", async () =>
        {
            await page.GotoAsync(_library.Server.Address.AbsoluteUri + "login");
            await page.Locator("#login-user-name").FillAsync(admin.UserName);
            await page.Locator("#login-password").FillAsync(admin.Password);
            await page.Locator("form.login-form button[type=submit]").ClickAsync();
            await page.Locator("[data-testid=nav-users]").WaitForAsync(Opts);
            await page.WaitForFunctionAsync("() => document.querySelectorAll('[data-testid=user-row],[data-testid=user-card]').length > 0", null, new PageWaitForFunctionOptions { Timeout = Wait });
        }))
        {
            return;
        }

        await MeasureAsync(page, "admin-users");
        await PageProbeScript.ScrollToEndAsync(page);
        await MeasureAsync(page, "admin-users-end");

        // Task 5.4g: the question with the names of the phones that are not encrypted yet (the check's own logins).
        if (await TryAsync("admin-only-encrypted-dialog", async () =>
        {
            await page.GetByTestId("only-encrypted-button").ClickAsync();
            await page.GetByTestId("confirm-dialog").WaitForAsync(Opts);
        }))
        {
            await MeasureAsync(page, "admin-only-encrypted-dialog");
            await page.GetByTestId("confirm-cancel").ClickAsync();
            await page.GetByTestId("confirm-dialog").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = Wait });
        }

        // A question dialog of the page (the quota one), judged by rule R9 like the other dialogs.
        if (await TryAsync("admin-quota-dialog", async () =>
        {
            await page.Locator("[data-testid=table-menu-button]:visible, [data-testid=card-menu-button]:visible").First.ClickAsync();
            await page.Locator("[data-testid=action-quota]:visible").First.ClickAsync();
            await page.GetByTestId("confirm-dialog").WaitForAsync(Opts);
        }))
        {
            await MeasureAsync(page, "admin-quota-dialog");
            await page.GetByTestId("confirm-cancel").ClickAsync();
            await page.GetByTestId("confirm-dialog").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = Wait });
        }

        if (await TryAsync("admin-invites", async () =>
        {
            await page.Locator("[data-testid=nav-invites]").ClickAsync();
            await page.Locator("[data-testid=make-invite]").WaitForAsync(Opts);
        }))
        {
            await MeasureAsync(page, "admin-invites");
            if (await TryAsync("admin-invites-qr", async () =>
            {
                await page.Locator("[data-testid=make-invite]").ClickAsync();
                await page.Locator("[data-testid=invite-qr]").WaitForAsync(Opts);
                await page.WaitForFunctionAsync("() => { const i = document.querySelector('[data-testid=invite-qr]'); return i && i.complete && i.naturalWidth > 0; }");
            }))
            {
                await MeasureAsync(page, "admin-invites-qr");
                await PageProbeScript.ScrollToEndAsync(page);
                await MeasureAsync(page, "admin-invites-qr-end");
            }
        }

        if (await TryAsync("admin-report", async () =>
        {
            await page.Locator("[data-testid=nav-report]").ClickAsync();
            await page.Locator("[data-testid=report-totals]").WaitForAsync(Opts);
        }))
        {
            await MeasureAsync(page, "admin-report");
            await PageProbeScript.ScrollToEndAsync(page);
            await MeasureAsync(page, "admin-report-end");
        }

        if (await TryAsync("account-password", async () =>
        {
            await page.Locator("[data-testid=nav-password]").ClickAsync();
            await page.Locator("input[type=password]").First.WaitForAsync(Opts);
        }))
        {
            await MeasureAsync(page, "account-password");

            // Task 4.10b: the admin's Recovery code card with a new code on the screen (the code is shown once, in the shared box).
            // It makes a new code for the check's admin; the admin's password stays, so the next size logs in the same way.
            if (await TryAsync("account-recovery-code", async () =>
            {
                await page.Locator("[data-testid=recovery-new]").ClickAsync();
                await page.Locator("[data-testid=recovery-current-password]").FillAsync(admin.Password);
                await page.Locator("[data-testid=recovery-make]").ClickAsync();
                await page.Locator("[data-testid=recovery-code]").WaitForAsync(Opts);
            }))
            {
                await MeasureAsync(page, "account-recovery-code");
                await PageProbeScript.ScrollToEndAsync(page);
                await MeasureAsync(page, "account-recovery-code-end");
            }
        }

        // Task 4.10b: "Forgot password?" (no login needed). Only the words, the form and its messages: a real recovery would change the
        // admin's password that the other sizes still use.
        if (await TryAsync("forgot-password", async () =>
        {
            await page.GotoAsync(_library.Server.Address.AbsoluteUri + "forgot-password");
            await page.Locator("[data-testid=forgot-admin-ways]").WaitForAsync(Opts);
        }))
        {
            await MeasureAsync(page, "forgot-password");
            if (await TryAsync("forgot-password-errors", async () =>
            {
                await page.Locator("[data-testid=forgot-submit]").ClickAsync();
                await page.Locator("[data-testid=forgot-code-error]").WaitForAsync(Opts);
            }))
            {
                await PageProbeScript.ScrollToEndAsync(page);
                await MeasureAsync(page, "forgot-password-errors-end");
            }
        }

        // The page a phone's camera app opens for an invite (no login needed; the code behind the "#" is never read by the page).
        if (await TryAsync("invite-page", async () =>
        {
            await page.GotoAsync(_library.Server.Address.AbsoluteUri + "invite#v=1&id=00000000000000000000000000000001&code=AAAAAAAAAAAAAAAAAAAAAA");
            await page.Locator("main, [data-testid=invite-instructions]").First.WaitForAsync(Opts);
            await Task.Delay(300, _token);
        }))
        {
            await MeasureAsync(page, "invite-page");
        }
    }

    private async Task CancelAsync(IPage page, string screen) =>
        await TryAsync(screen, async () =>
        {
            await page.Locator("[data-testid=confirm-cancel]").ClickAsync();
            await page.Locator("[data-testid=confirm-dialog]").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached, Timeout = Wait });
        });

    private static async Task WaitImagesAsync(IPage page)
    {
        try
        {
            await page.WaitForFunctionAsync(
                "() => { const imgs = [...document.querySelectorAll('img')].slice(0, 12); return imgs.length >= 3 && imgs.every(i => i.complete && i.naturalWidth > 0); }",
                null, new PageWaitForFunctionOptions { Timeout = 20_000 });
        }
        catch (TimeoutException)
        {
            // A picture that does not load is not a layout problem: measure anyway.
        }
    }

    // =====================================================================================================================
    // the setup wizard, on a temporary empty server (like check 2.3)
    // =====================================================================================================================

    private static ILocator Button(IPage page, string name) =>
        page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = name, Exact = true });

    private static Task WaitForStepAsync(IPage page, int step) =>
        page.Locator("[data-testid=step-counter]").Filter(new LocatorFilterOptions { HasText = $"Step {step} of 5" })
            .WaitForAsync(new LocatorWaitForOptions { Timeout = 90_000 });

    private async Task WizardScreensAsync(bool all)
    {
        // The wizard runs whole (a server restart in the middle) at four sizes; step 1 only at the others would add little.
        var sizes = all
            ? new[] { ("wizard-320x568", 320, 568, true), ("wizard-568x320", 568, 320, true), ("wizard-768x1024", 768, 1024, false), ("wizard-1280x800", 1280, 800, false) }
            : [];
        foreach (var (name, width, height, touch) in sizes)
        {
            _token.ThrowIfCancellationRequested();
            await WizardAtAsync(name, width, height, touch);
        }
    }

    // A stopped server (or the virus scanner right behind it) can hold the folder for a moment: "Access is denied" on the first try
    // (seen in the 4.3b gate). Try again for up to 10 seconds; a folder that stays locked still fails the check.
    private async Task MoveWhenReleasedAsync(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
            {
                await Task.Delay(500, _token);
            }
        }
    }

    // Task 4.2c: the "library not found" page (the server's library folder is missing), at the same four sizes as the wizard.
    // A temporary server makes its library, is stopped, the folder is renamed away (a "disk that is not connected"), and it starts again.
    private async Task LibraryNotFoundScreensAsync()
    {
        _run.Note("==== library not found: the page of a server whose library folder is missing ====");
        await using var server = await TempServer.StartAsync(_run.Server, _token, makeConfigJson: (folder, port) =>
            new System.Text.Json.Nodes.JsonObject { ["StorageRoot"] = Path.Combine(folder, "library"), ["Port"] = port }.ToJsonString());
        await server.StopServerAsync();
        var library = Path.Combine(server.Folder, "library");
        await MoveWhenReleasedAsync(library, library + "-away");
        await server.StartServerAsync(_token);
        _run.ExpectErrorAnswer("/api/v1/", 503);

        foreach (var (name, width, height, touch) in new[] { ("libnotfound-320x568", 320, 568, true), ("libnotfound-568x320", 568, 320, true), ("libnotfound-768x1024", 768, 1024, false), ("libnotfound-1280x800", 1280, 800, false) })
        {
            _token.ThrowIfCancellationRequested();
            _sizeName = name;
            _step = 0;
            _touch = touch;
            Progress(name);
            var page = await _run.NewPageAsync(width, height, touch);
            await page.GotoAsync(_run.Url("/"));
            if (await TryAsync("library-not-found", async () => await page.Locator("[data-testid=library-not-found]").WaitForAsync(Opts)))
            {
                await MeasureAsync(page, "library-not-found");
            }
        }
    }

    private async Task WizardAtAsync(string name, int width, int height, bool touch)
    {
        _sizeName = name;
        _step = 0;
        _touch = touch;
        Progress(name);
        _run.Note($"==== {name}: the setup wizard on a temporary empty server ====");
        await using var server = await TempServer.StartAsync(_run.Server, _token);
        var page = await _run.NewPageAsync(width, height, touch);
        _run.ExpectErrorAnswer("/api/v1/setup/state", 409);

        await page.GotoAsync(_run.Url("/"));
        if (!await TryAsync("wizard-step-1", async () =>
        {
            await page.WaitForURLAsync("**/setup", new PageWaitForURLOptions { Timeout = 60_000 });
            await WaitForStepAsync(page, 1);
            await page.Locator("[data-testid=folder-space]").WaitForAsync(Opts);
        }))
        {
            return;
        }

        await MeasureAsync(page, "wizard-step-1-folder");
        var folderBox = page.GetByLabel("Folder", new PageGetByLabelOptions { Exact = true });
        await TryAsync("wizard-step-1-error", async () =>
        {
            await folderBox.FillAsync("photos");
            await Button(page, "Check this folder").ClickAsync();
            await page.Locator("[data-testid=folder-report] [data-testid=issue-NotFullPath]").WaitForAsync(Opts);
        });
        await MeasureAsync(page, "wizard-step-1-error");

        if (!await TryAsync("wizard-step-2", async () =>
        {
            await folderBox.FillAsync(server.StorageFolder);
            await Button(page, "Check this folder").ClickAsync();
            await page.Locator("[data-testid=folder-report]").WaitForAsync(Opts);
            if (await page.Locator("#confirm-warnings").CountAsync() > 0)
            {
                await page.GetByLabel("Use this folder anyway").CheckAsync();
            }

            await Button(page, "Use this folder").ClickAsync();
            await WaitForStepAsync(page, 2);
        }))
        {
            return;
        }

        await MeasureAsync(page, "wizard-step-2-admin");
        await TryAsync("wizard-step-2-errors", async () =>
        {
            await Button(page, "Next").ClickAsync();
            await page.Locator("#setup-user-name + [data-testid=error-userName]").WaitForAsync(Opts);
        });
        await MeasureAsync(page, "wizard-step-2-errors");

        if (!await TryAsync("wizard-step-3", async () =>
        {
            await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync("admin");
            await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync("correct horse battery");
            await page.GetByLabel("Password again").FillAsync("correct horse battery");
            await Button(page, "Next").ClickAsync();
            await WaitForStepAsync(page, 3);
        }))
        {
            return;
        }

        await MeasureAsync(page, "wizard-step-3-limit");
        if (!await TryAsync("wizard-step-4", async () =>
        {
            await page.GetByLabel("Set a limit").CheckAsync();
            await page.GetByLabel("Limit in GB").FillAsync("99999999");
            await Button(page, "Next").ClickAsync();
            await page.Locator("#setup-limit-gb + [data-testid=error-maxStorageGb]").WaitForAsync(Opts);
        }))
        {
            return;
        }

        await MeasureAsync(page, "wizard-step-3-error");
        if (!await TryAsync("wizard-step-4-name", async () =>
        {
            await page.GetByLabel("Limit in GB").FillAsync("5");
            await Button(page, "Next").ClickAsync();
            await WaitForStepAsync(page, 4);
        }))
        {
            return;
        }

        await MeasureAsync(page, "wizard-step-4-name");
        if (!await TryAsync("wizard-step-5", async () =>
        {
            await page.GetByLabel("Server name").FillAsync("Check server");
            await Button(page, "Finish").ClickAsync();
            await WaitForStepAsync(page, 5);
        }))
        {
            return;
        }

        await MeasureAsync(page, "wizard-step-5-done");
    }
}
