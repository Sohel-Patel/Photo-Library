using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// One run of a check: opens pages, takes screenshots, and keeps the list of passed and failed steps.
/// It also watches every page for console errors and for answers with an error status (400 or more):
/// those fail the run unless the check said it expects them.
/// </summary>
public sealed class CheckRun(IBrowser browser, Uri server, string outputFolder, TextWriter output, DevCredentials? credentials, string? device = null) : IAsyncDisposable
{
    /// <summary>The dev login, for checks that log in through the web page. Never print it or write it to a screenshot.</summary>
    public DevCredentials Credentials =>
        credentials ?? throw new InvalidOperationException("This check was started without the dev login.");

    private readonly List<IBrowserContext> _contexts = [];
    private readonly List<string> _tempFolders = [];
    private readonly List<(string PathPart, int Status)> _expectedErrors = [];
    private readonly List<(string Url, int Status)> _errorAnswers = [];
    private readonly List<string> _consoleErrors = [];

    public Uri Server => server;

    /// <summary>The folder the screenshots and the report go to.</summary>
    public string OutputFolder => outputFolder;

    /// <summary>The serial named with --device (or PL_DEVICE) for the phone checks; null when the person named none (then exactly one device must be connected).</summary>
    public string? Device => device;

    public int Failures { get; private set; }

    /// <summary>The full address of a server link such as "/api/v1/files/...".</summary>
    public string Url(string relative) => new Uri(server, relative.TrimStart('/')).AbsoluteUri;

    public void Note(string text) => output.WriteLine($"       {text}");

    /// <summary>Writes PASS or FAIL for one step.</summary>
    public void Check(bool ok, string step)
    {
        output.WriteLine($"{(ok ? "PASS" : "FAIL")}   {step}");
        if (!ok)
        {
            Failures++;
        }
    }

    /// <summary>Writes SKIP for a step that cannot run now (and says what is needed). It does not count as a failure.</summary>
    public void Skip(string step) => output.WriteLine($"SKIP   {step}");

    /// <summary>An error answer the check causes on purpose (for example a 403 for a changed link).</summary>
    public void ExpectErrorAnswer(string pathPart, int status) => _expectedErrors.Add((pathPart, status));

    /// <summary>
    /// A new page in a new, empty browser (no cookies, no storage, no login).
    /// For a phone size pass <paramref name="isMobile"/> true, for example 390 x 844.
    /// </summary>
    public async Task<IPage> NewPageAsync(int width = 1280, int height = 800, bool isMobile = false, float deviceScaleFactor = 1)
    {
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = width, Height = height },
            IsMobile = isMobile,
            HasTouch = isMobile,
            DeviceScaleFactor = deviceScaleFactor,
        });
        _contexts.Add(context);

        return Watch(await context.NewPageAsync());
    }

    /// <summary>
    /// A second tab in the SAME browser as <paramref name="page"/>: it shares localStorage and cookies with it,
    /// like a second tab of the person's browser. Its errors are watched like the first page's.
    /// </summary>
    public async Task<IPage> NewTabAsync(IPage page) => Watch(await page.Context.NewPageAsync());

    /// <summary>The browser type of the check's Chrome. A check that connects to another browser (the phone's WebView) uses it.</summary>
    public IBrowserType BrowserType => browser.BrowserType;

    /// <summary>Saves bytes (for example a phone screenshot) in the output folder and prints the name.</summary>
    public async Task SaveFileAsync(string fileName, byte[] bytes, CancellationToken cancellationToken)
    {
        await File.WriteAllBytesAsync(Path.Combine(outputFolder, fileName), bytes, cancellationToken);
        Note($"screenshot: {fileName}");
    }

    /// <summary>Starts watching a page for console errors and error answers (judged in <see cref="CheckBrowserErrors"/>).</summary>
    public IPage Watch(IPage page)
    {
        page.Console += (_, message) =>
        {
            // "Failed to load resource" repeats an error answer, which is judged below with its address.
            if (message.Type == "error" && !message.Text.StartsWith("Failed to load resource", StringComparison.Ordinal))
            {
                _consoleErrors.Add(message.Text);
            }
        };
        page.PageError += (_, error) => _consoleErrors.Add(error);
        page.Response += (_, response) =>
        {
            if (response.Status >= 400)
            {
                _errorAnswers.Add((response.Url, response.Status));
            }
        };
        return page;
    }

    /// <summary>Saves a screenshot in the output folder and prints its name.</summary>
    public async Task ScreenshotAsync(IPage page, string fileName, bool fullPage = false)
    {
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(outputFolder, fileName), FullPage = fullPage });
        Note($"screenshot: {fileName}");
    }

    /// <summary>
    /// Writes a temporary HTML test page into the check folder's temp folder (<see cref="LocalFolders.Temp"/>) and returns its address.
    /// It is deleted when the run ends.
    /// </summary>
    public async Task<string> WriteTestPageAsync(string html, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(LocalFolders.Temp, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        _tempFolders.Add(folder);

        var file = Path.Combine(folder, "test-page.html");
        await File.WriteAllTextAsync(file, html, cancellationToken);
        return new Uri(file).AbsoluteUri;
    }

    /// <summary>The last steps of every check: no console errors, no error answers that were not expected.</summary>
    public void CheckBrowserErrors()
    {
        var unexpected = _errorAnswers
            .Where(answer => !IsExpected(answer.Url, answer.Status))
            .Select(answer => $"{answer.Status} {new Uri(answer.Url).AbsolutePath}")
            .ToList();

        Check(_consoleErrors.Count == 0, "No console errors");
        foreach (var error in _consoleErrors)
        {
            Note(error);
        }

        Check(unexpected.Count == 0, "No unexpected error answers (the expected 403s and a missing /favicon.ico are allowed)");
        foreach (var answer in unexpected)
        {
            Note(answer);
        }
    }

    private bool IsExpected(string url, int status) =>
        // Chrome asks for /favicon.ico when it shows an image on its own; the server has no icon (yet).
        (status == 404 && new Uri(url).AbsolutePath == "/favicon.ico")
        || _expectedErrors.Any(expected => expected.Status == status && url.Contains(expected.PathPart, StringComparison.Ordinal));

    /// <summary>Closes the pages and deletes the test pages. Safe to call more than once.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var context in _contexts)
        {
            await context.DisposeAsync();
        }

        _contexts.Clear();

        foreach (var folder in _tempFolders)
        {
            Directory.Delete(folder, recursive: true);
            Check(!Directory.Exists(folder), "Temporary test page deleted");
        }

        _tempFolders.Clear();
    }
}
