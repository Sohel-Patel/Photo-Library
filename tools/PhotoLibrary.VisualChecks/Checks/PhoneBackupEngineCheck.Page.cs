using System.Globalization;
using System.Text.Json;
using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>One item row of the engine page (what the phone's backup list says about one file).</summary>
public sealed record EngineItem(string Name, string State, string Reason, int Tries, long Offset, long Size, string Sha, bool Sent, bool Gone, string Problem);

/// <summary>What the Debug engine page shows at one moment (read through the WebView's debug link; read-only).</summary>
public sealed class EngineView(JsonElement root)
{
    private string Get(string block, string key)
    {
        if (root.TryGetProperty(block, out var b) && b.ValueKind == JsonValueKind.Object && b.TryGetProperty(key, out var value))
        {
            return value.GetString() ?? "";
        }

        return "";
    }

    private long Long(string block, string key) => long.TryParse(Get(block, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    public bool Present => root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.Object;

    public bool SqliteOk => Get("sqlite", "ok") == "true";

    public string SqliteVersion => Get("sqlite", "version");

    public bool Running => Get("status", "running") == "true";

    public bool Paused => Get("status", "paused") == "true";

    public int RunsStarted => (int)Long("status", "runsStarted");

    public int RunsEnded => (int)Long("status", "runsEnded");

    public string Stage => Get("status", "stage");

    public string File => Get("status", "file");

    public long BytesDone => Long("status", "bytesDone");

    public long BytesTotal => Long("status", "bytesTotal");

    public long RunBytes => Long("status", "runBytes");

    public string Kind => Get("result", "kind");

    public string Message => Get("result", "message");

    public string ResultReason => Get("result", "reason");

    public long Confirmed => Long("result", "confirmed");

    public long Uploaded => Long("result", "uploaded");

    public long BytesSent => Long("result", "bytesSent");

    public long BackedUp => Long("summary", "backedUp");

    public long Waiting => Long("summary", "waiting");

    public long NotAcceptedType => Long("summary", "notAcceptedType");

    public long NotAcceptedRefused => Long("summary", "notAcceptedRefused");

    public long TooBig => Long("summary", "tooBig");

    public long DeletedOnServer => Long("summary", "deletedOnServer");

    public long Skipped => Long("summary", "skipped");

    /// <summary>Items outside the backup choice (task 5.2c), and the albums of those the server does not have ("Name=count|...").</summary>
    public long Outside => Long("summary", "outside");

    public string Albums => Get("summary", "albums");

    public bool NothingInChoice => Get("summary", "nothingInChoice") == "true";

    public long FilesOpened => Long("io", "filesOpened");

    public long BytesRead => Long("io", "bytesRead");

    public IReadOnlyList<string> ItemsRead => Get("io", "itemsRead").Split('|', StringSplitOptions.RemoveEmptyEntries);

    public string HashText => Get("hash", "text");

    public string CommandText => Get("command", "text");

    public bool CommandBusy => Get("command", "busy") == "true";

    public int CommandCount => (int)Long("command", "count");

    public IReadOnlyList<string> LogLines => root.TryGetProperty("log", out var log) && log.GetString() is { } text
        ? text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        : [];

    public IReadOnlyList<EngineItem> Items
    {
        get
        {
            var list = new List<EngineItem>();
            if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    string S(string key) => item.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
                    long.TryParse(S("offset"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset);
                    long.TryParse(S("size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
                    int.TryParse(S("tries"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tries);
                    list.Add(new EngineItem(S("name"), S("state"), S("reason"), tries, offset, size, S("sha"), S("sent") == "true", S("gone") == "true", S("problem")));
                }
            }

            return list;
        }
    }

    public EngineItem? Item(string name) => Items.FirstOrDefault(i => i.Name == name && !i.Gone);

    public override string ToString() =>
        $"running={Running} paused={Paused} stage={Stage} file={File} {BytesDone}/{BytesTotal} result={Kind} backedUp={BackedUp} waiting={Waiting}";
}

public sealed partial class PhoneBackupEngineCheck
{
    private const string ReadScript = """
        () => {
          const q = id => document.querySelector(`[data-testid=${id}]`);
          const ds = id => { const e = q(id); return e ? { ...e.dataset, text: e.textContent } : null; };
          return {
            sqlite: ds('engine-sqlite'), status: ds('engine-status'), result: ds('engine-result'), summary: ds('engine-summary'),
            io: ds('engine-io'), hash: ds('engine-hash-result'), command: ds('engine-command-result'),
            items: [...document.querySelectorAll('[data-testid=engine-item]')].map(e => ({ ...e.dataset })),
            log: q('engine-log') ? q('engine-log').textContent : ''
          };
        }
        """;

    /// <summary>Reads the engine page now. A read that fails while the page is changing (a render in the middle) is tried again.</summary>
    private async Task<EngineView> ReadAsync()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new EngineView(await _d.Page.EvaluateAsync<JsonElement>(ReadScript));
            }
            catch (PlaywrightException) when (attempt < 4)
            {
                await Task.Delay(500, _token);
            }
        }
    }

    /// <summary>Waits until the condition holds (reads the page every 0.7 s). Null when the time is up.</summary>
    private async Task<EngineView?> WaitViewAsync(Func<EngineView, bool> condition, TimeSpan timeout)
    {
        var stop = DateTime.UtcNow + timeout;
        while (true)
        {
            var view = await ReadAsync();
            if (condition(view))
            {
                return view;
            }

            if (DateTime.UtcNow > stop)
            {
                return null;
            }

            await Task.Delay(700, _token);
        }
    }

    /// <summary>Opens the Debug engine page by the app's own router (the page is in no menu).</summary>
    private async Task OpenEnginePageAsync()
    {
        await _d.Page.EvaluateAsync("() => Blazor.navigateTo('engine-test')");
        if (!await _d.WaitAsync("engine-status", 30))
        {
            throw new VisualCheckException("The Debug engine page did not open (no engine-status on the page).");
        }

        await _d.Page.EvaluateAsync("() => window.scrollTo(0, 0)");
    }

    /// <summary>Types a command into the page's box and taps "Do" with a real finger; waits until the page says the command ended.</summary>
    private async Task<EngineView> CommandAsync(string command, TimeSpan? timeout = null)
    {
        var before = (await ReadAsync()).CommandCount;
        await _d.Page.FillAsync("[data-testid=engine-command]", command);
        await _d.Page.EvaluateAsync("() => window.scrollTo(0, 0)");
        await TapElementAsync("[data-testid=engine-do]");
        var done = await WaitViewAsync(v => v.CommandCount > before, timeout ?? TimeSpan.FromMinutes(3))
            ?? throw new VisualCheckException($"The command \"{command}\" did not end in time (the page says: {(await ReadAsync()).CommandText}).");
        if (done.CommandText.StartsWith("FAILED", StringComparison.Ordinal) || done.CommandText.StartsWith("unknown", StringComparison.Ordinal))
        {
            throw new VisualCheckException($"The command \"{command}\" failed: {done.CommandText}");
        }

        return done;
    }

    /// <summary>Taps a button of the page with a real finger (scrolled to the top first: the buttons are the first thing on the page).</summary>
    private int _runsEndedBefore;

    private async Task TapEngineAsync(string testId)
    {
        if (testId == "engine-run")
        {
            var before = await ReadAsync();
            _runsEndedBefore = before.RunsEnded; // so the result of the run BEFORE this one is not mistaken for the new one
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                await _d.Page.EvaluateAsync("() => window.scrollTo(0, 0)");
                await TapElementAsync("[data-testid=engine-run]");
                // A tap right after an app start can be lost while the page draws: the run must really have started.
                if (await WaitViewAsync(v => v.RunsStarted > before.RunsStarted, TimeSpan.FromSeconds(15)) is not null)
                {
                    return;
                }

                _run.Note($"the Run tap did not start a run (try {attempt}), tapping again");
            }

            return;
        }

        await _d.Page.EvaluateAsync("() => window.scrollTo(0, 0)");
        await TapElementAsync($"[data-testid={testId}]");
    }

    private Task<EngineView?> WaitRunEndedAsync(TimeSpan timeout) =>
        WaitViewAsync(v => !v.Running && v.RunsEnded > _runsEndedBefore && v.Kind.Length > 0, timeout);
}

public sealed partial class PhoneBackupEngineCheck
{
    /// <summary>
    /// A real finger tap on an element, WITHOUT asking uiautomator where the WebView is every time: while an upload runs the page changes
    /// all the time, and <c>uiautomator dump</c> then fails ("could not get idle state"). The WebView does not move while the app is in
    /// front, so its place is read once (and cached by <see cref="PhoneWebView.WebViewPlaceAsync"/>), the element's box comes from the page.
    /// </summary>
    private async Task TapElementAsync(string selector)
    {
        var place = await _d.View.WebViewPlaceAsync(_token);
        var box = await _d.Page.EvaluateAsync<double[]?>(
            "(selector) => { const e = document.querySelector(selector); if (!e) return null; const r = e.getBoundingClientRect(); return [r.left, r.top, r.width, r.height, window.devicePixelRatio]; }",
            selector) ?? throw new VisualCheckException($"'{selector}' is not on the page.");
        var (x, y) = PhoneScreen.TapPoint(box[0] + (box[2] / 2), box[1] + (box[3] / 2), box[4], place);
        await _adb.RunAsync(["shell", "input", "tap", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)], _token);
    }
}
