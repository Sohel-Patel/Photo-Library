using System.Diagnostics;
using System.Text.Json;
using System.Web;
using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Step 7 of check 2.4: the photo grid with a BIG made-up library (<see cref="FakeLibrary"/>, 120 months x 800 items),
/// at one screen size, against one server (the Debug dev server or the Release server). The browser's
/// <c>timeline/buckets</c> and <c>assets</c> requests are answered by the check itself; every thumbnail is one real
/// link signed by the server under test. It checks the page height, that only what is near the screen loads, a jump
/// to the middle, that the page never holds more than 2,500 cells, and that a thrown-away month loads again.
/// It measures how smooth scrolling is (<see cref="FrameStats"/>), and at phone size a drag that selects 1,000 photos while the page scrolls by
/// itself (task 5.1h). The long press is only in the phone app, whose Release build cannot be measured from outside, so for that step the check
/// switches the long press on in the web page: the same component, the same scripts, the same rules.
/// </summary>
public static class BigLibraryStep
{
    public const int Months = 120;
    public const int ItemsPerMonth = 800;
    public const int MaxCells = 2500;

    // TimelineState.DefaultMaxLoadedItems: above this the page throws far months away (the UI project is not referenced here).
    private const int LoadedItemsLimit = 2000;

    // The scroll test: the same numbers on every server and size, so the results can be compared.
    private const int SteadySpeedPxPerSecond = 4000;
    private const int SteadySeconds = 8;
    private const int JumpHoldMs = 1500;
    private static readonly int[] JumpMonths = [10, 25, 40, 55, 70, 85, 100, 115];
    private const int MiddleMonth = Months / 2;
    private const string AllSelected = "1,000 selected"; // FakeLibrary.SelectionLimit

    /// <summary>The scroll timing of one size on one server.</summary>
    public sealed record Timing(string Label, FrameStats Steady, FrameStats Jumps, FrameStats? Drag);

    /// <param name="label">For example "desktop, Debug": put in front of every step.</param>
    /// <param name="server">The server the page is opened on.</param>
    /// <param name="smallLink">A real small-thumbnail link signed by <paramref name="server"/>.</param>
    /// <returns>The scroll timing, or null when the grid did not appear.</returns>
    public static async Task<Timing?> RunAsync(
        CheckRun run, Uri server, string label, string sizeName, int width, int height, bool isMobile, string smallLink)
    {
        var fake = new FakeLibrary(Months, ItemsPerMonth, smallLink);
        var page = await run.NewPageAsync(width, height, isMobile);

        // The check answers the grid's API calls with the made-up library. Everything else goes to the real server.
        var asked = new List<string>(); // the month of every page the browser asked for, in order
        var itemsSent = 0;
        await page.RouteAsync(url => IsApiPath(url, server, "/api/v1/timeline/buckets"), route =>
            route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = fake.BucketsJson() }));
        await page.RouteAsync(url => IsApiPath(url, server, "/api/v1/assets"), route =>
        {
            var query = HttpUtility.ParseQueryString(new Uri(route.Request.Url).Query);
            var month = query["month"] ?? "";
            var answer = fake.Page(month, query["cursor"]);
            lock (asked)
            {
                asked.Add(month);
                itemsSent += answer.Items.Count;
            }

            return route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 200,
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(answer, JsonSerializerOptions.Web),
            });
        });
        int AskedCount() { lock (asked) { return asked.Count; } }
        List<string> AskedSince(int start) { lock (asked) { return asked.Skip(start).ToList(); } }

        if (isMobile)
        {
            await page.RouteAsync("**/js/timeline*.js", async route =>
            {
                var answer = await route.FetchAsync();
                await route.FulfillAsync(new RouteFulfillOptions { Response = answer, Body = WithLongPress(await answer.TextAsync()) });
            });
        }

        await PageLogin.LoginAsync(run, page, server);

        // ---- All months are there, and the page is as tall as the made-up library needs ----
        var labels = page.GetByTestId("month-label");
        var allMonths = await TimelineCheck.WaitUntilCountAsync(labels, Months, timeoutSeconds: 30);
        run.Check(allMonths, $"[{label}] big library: the page shows all {Months} months ({fake.TotalItems:N0} items)");
        if (!allMonths)
        {
            return null;
        }

        run.Check(await page.GetByTestId("select-button").CountAsync() == 1, $"[{label}] big library: photos can be selected (the Select button is there), so the scrolling is measured with selection");

        var grid = await page.EvaluateAsync<JsonElement>(
            "() => { const r = document.querySelector('[data-testid=timeline]').getBoundingClientRect(); return { width: r.width, height: r.height }; }");
        var gridWidth = grid.GetProperty("width").GetDouble();
        var gridHeight = grid.GetProperty("height").GetDouble();
        var expectedHeight = fake.ExpectedGridHeight(gridWidth);
        run.Check(Math.Abs(gridHeight - expectedHeight) <= expectedHeight * 0.005,
            $"[{label}] big library: the grid is {gridHeight:N0} px tall, expected about {expectedHeight:N0} px ({gridHeight / height:N0} screens)");

        // ---- The first screen: only the newest month is asked for ----
        var firstShown = await TimelineCheck.WaitUntilAsync(page, TimelineCheck.VisibleImagesAllLoadedScript, timeoutSeconds: 30);
        await TimelineCheck.SettleAsync(AskedCount);
        var firstPages = AskedCount();
        var totalPages = Months * ((ItemsPerMonth + fake.PageSize - 1) / fake.PageSize);
        run.Check(firstShown && firstPages <= 3, $"[{label}] big library: the first screen shows its thumbnails after only {firstPages} of {totalPages} month pages were asked for");
        var oldest = FakeLibrary.MonthKey(Months - 1);
        var oldestCells = await page.Locator($"[data-month='{oldest}'] .cell").CountAsync();
        run.Check(oldestCells == 0, $"[{label}] big library: the oldest month ({oldest}) is still an empty block");

        // ---- Jump to the middle: that month loads quickly, the months on the way do not load ----
        var beforeJump = AskedCount();
        var watch = Stopwatch.StartNew();
        await page.EvaluateAsync(JumpToMiddleOfMonthScript, FakeLibrary.MonthKey(MiddleMonth));
        var middleShown = await TimelineCheck.WaitUntilAsync(page, TimelineCheck.VisibleImagesAllLoadedScript, timeoutSeconds: 15);
        var middleSeconds = watch.Elapsed.TotalSeconds;
        run.Check(middleShown && middleSeconds <= 5,
            $"[{label}] big library: after a jump to the middle ({FakeLibrary.MonthKey(MiddleMonth)}) its thumbnails show within {middleSeconds:0.0} s (limit 5 s)");
        await TimelineCheck.SettleAsync(AskedCount);
        var jumpPages = AskedSince(beforeJump);
        var neighbours = new[] { MiddleMonth - 1, MiddleMonth, MiddleMonth + 1 }.Select(FakeLibrary.MonthKey).ToHashSet();
        run.Check(jumpPages.Count < 15 && jumpPages.All(neighbours.Contains),
            $"[{label}] big library: the jump asked for {jumpPages.Count} pages (fewer than 15), only of that month and its neighbours ({string.Join(", ", jumpPages.Distinct())})");
        await run.ScreenshotAsync(page, $"4-big-middle-{sizeName}-{label.Split(", ")[^1]}.png");

        // ---- Scroll timing: a steady scroll from the top, then fast jumps ----
        var beforeSteady = AskedCount();
        var steady = await MeasureAsync(page, SteadyScrollScript, new { speed = SteadySpeedPxPerSecond, seconds = SteadySeconds });
        var steadyPages = AskedCount() - beforeSteady;
        run.Check(steadyPages > 0, $"[{label}] big library: a steady scroll ({SteadySpeedPxPerSecond} px/s for {SteadySeconds} s) asked for {steadyPages} more pages on the way");
        run.Note($"[{label}] steady scroll: {steady.Stats}");

        var jumps = await MeasureAsync(page, JumpsScript, new { months = JumpMonths.Select(FakeLibrary.MonthKey).ToArray(), holdMs = JumpHoldMs });
        run.Note($"[{label}] {JumpMonths.Length} fast jumps ({JumpHoldMs} ms each): {jumps.Stats}");

        // ---- The page stays small: far months are thrown away ----
        await TimelineCheck.SettleAsync(AskedCount);
        var cellsNow = await page.Locator(".cell").CountAsync();
        var mostCells = Math.Max(cellsNow, Math.Max(steady.MaxCells, jumps.MaxCells));
        int sent;
        lock (asked)
        {
            sent = itemsSent;
        }

        run.Check(sent > LoadedItemsLimit && mostCells < MaxCells,
            $"[{label}] big library: {sent:N0} items were loaded in all, but the page never held more than {mostCells:N0} cells (limit {MaxCells:N0})");

        // ---- A month that was thrown away loads again when you come back ----
        var firstJump = FakeLibrary.MonthKey(JumpMonths[0]);
        var dropped = await page.Locator($"[data-month='{firstJump}'] [data-testid=month-cells]").CountAsync() == 0;
        var beforeBack = AskedCount();
        await page.EvaluateAsync(JumpToMiddleOfMonthScript, firstJump);
        var backShown = await TimelineCheck.WaitUntilAsync(page, TimelineCheck.VisibleImagesAllLoadedScript, timeoutSeconds: 15);
        var askedAgain = AskedSince(beforeBack).Contains(firstJump);
        run.Check(dropped && backShown && askedAgain,
            $"[{label}] big library: {firstJump} was thrown away while far away{(dropped ? "" : " (NOT)")}; coming back, it was asked for again{(askedAgain ? "" : " (NOT)")} and shows its thumbnails{(backShown ? "" : " (NOT)")}");
        await run.ScreenshotAsync(page, $"5-big-back-{sizeName}-{label.Split(", ")[^1]}.png");
        run.Check(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth"),
            $"[{label}] big library: nothing sticks out to the side");

        FrameStats? drag = null;
        if (isMobile)
        {
            await page.EvaluateAsync("() => window.scrollTo({ top: 0, behavior: 'instant' })");
            await TimelineCheck.WaitUntilAsync(page, TimelineCheck.VisibleImagesAllLoadedScript, timeoutSeconds: 15);
            await TimelineCheck.SettleAsync(AskedCount);
            drag = await DragAsync(run, page, label, sizeName);
        }

        await page.Context.CloseAsync();
        return new Timing(label, steady.Stats, jumps.Stats, drag);
    }

    /// <summary>The script of the grid with the long press switched on. An error when the script does not look as expected any more.</summary>
    public static string WithLongPress(string script)
    {
        const string start = "export function start(dotNet, root, longPress) {";
        return script.Contains(start, StringComparison.Ordinal)
            ? script.Replace(start, start + "\n    longPress = true; // check 2.4", StringComparison.Ordinal)
            : throw new VisualCheckException("timeline.js has no start(dotNet, root, longPress) any more: check 2.4 cannot switch the long press on");
    }

    // A finger holds the first photo, then stays at the bottom edge: the page scrolls by itself and the range grows to the limit.
    private static async Task<FrameStats> DragAsync(CheckRun run, IPage page, string label, string sizeName)
    {
        var place = await page.EvaluateAsync<double[]>("() => { const b = document.querySelector('[data-asset]').getBoundingClientRect(); return [b.left + b.width / 2, b.top + b.height / 2, innerHeight - 3]; }");
        var cdp = await page.Context.NewCDPSessionAsync(page);
        Task Finger(string type, double? y) => cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
        {
            ["type"] = type,
            ["touchPoints"] = y is null ? Array.Empty<object>() : new object[] { new Dictionary<string, object> { ["x"] = place[0], ["y"] = y.Value } },
        });

        var measuring = MeasureAsync(page, DragScript, new { count = AllSelected, timeoutMs = 60_000 });
        await Finger("touchStart", place[1]);
        var pressed = await TimelineCheck.WaitUntilAsync(page, "() => document.querySelector('[data-testid=selection-count]')?.textContent === '1 selected'", timeoutSeconds: 5);
        run.Check(pressed, $"[{label}] big library: a long press selects the first photo");
        await Finger("touchMove", place[2]);
        var (stats, maxCells) = await measuring;
        var count = await page.EvaluateAsync<string>("() => document.querySelector('[data-testid=selection-count]')?.textContent ?? 'no bar'");
        await Finger("touchEnd", null);
        run.Check(count == AllSelected,
            $"[{label}] big library: the finger at the bottom edge selects 1,000 photos in {stats.Seconds:0} s while the page scrolls by itself ({count}, at most {maxCells:N0} cells)");
        run.Note($"[{label}] drag that selects 1,000 photos: {stats}");
        await run.ScreenshotAsync(page, $"6-big-drag-{sizeName}-{label.Split(", ")[^1]}.png");
        await page.GetByTestId("selection-cancel").ClickAsync();
        run.Check(await TimelineCheck.WaitUntilAsync(page, "() => !document.querySelector('[data-testid=selection-bar], .cell.selected')", timeoutSeconds: 5),
            $"[{label}] big library: Cancel takes all marks away");
        return stats;
    }

    private static bool IsApiPath(string url, Uri server, string path)
    {
        var uri = new Uri(url);
        return uri.Authority == server.Authority && uri.AbsolutePath == path;
    }

    private static async Task<(FrameStats Stats, int MaxCells)> MeasureAsync(IPage page, string script, object argument)
    {
        var result = await page.EvaluateAsync<JsonElement>(script, argument);
        var times = result.GetProperty("times").EnumerateArray().Select(time => time.GetDouble()).ToList();
        return (FrameStats.From(times), result.GetProperty("maxCells").GetInt32());
    }

    // Puts the middle of a month in the middle of the screen, at once (no smooth scrolling).
    private const string JumpToMiddleOfMonthScript = """
        key => {
            const r = document.querySelector(`[data-month="${key}"]`).getBoundingClientRect();
            window.scrollTo({ top: r.top + scrollY + r.height / 2 - innerHeight / 2, behavior: 'instant' });
        }
        """;

    // From the top, scrolls down at a fixed speed (pixels per second) and notes the time of every frame the browser
    // draws. Every 6th frame it also counts the cells in the page. Returns { times, maxCells }.
    private const string SteadyScrollScript = """
        async ({ speed, seconds }) => {
            const cells = document.getElementsByClassName('cell');
            window.scrollTo({ top: 0, behavior: 'instant' });
            await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
            const times = [];
            let maxCells = cells.length;
            let start = 0;
            return await new Promise(resolve => {
                function frame(now) {
                    if (!start) start = now;
                    times.push(now);
                    if (times.length % 6 === 0) maxCells = Math.max(maxCells, cells.length);
                    const elapsed = now - start;
                    if (elapsed >= seconds * 1000) { resolve({ times, maxCells }); return; }
                    window.scrollTo({ top: speed * elapsed / 1000, behavior: 'instant' });
                    requestAnimationFrame(frame);
                }
                requestAnimationFrame(frame);
            });
        }
        """;

    // Notes the time of every frame, from before the finger goes down until the bar says this count. Returns { times, maxCells }.
    private const string DragScript = """
        ({ count, timeoutMs }) => new Promise(resolve => {
            const cells = document.getElementsByClassName('cell');
            const times = [];
            let maxCells = cells.length;
            const end = performance.now() + timeoutMs;
            function frame(now) {
                times.push(now);
                if (times.length % 6 === 0) maxCells = Math.max(maxCells, cells.length);
                const done = document.querySelector('[data-testid=selection-count]')?.textContent === count;
                if (done || now >= end) resolve({ times, maxCells }); else requestAnimationFrame(frame);
            }
            requestAnimationFrame(frame);
        })
        """;

    // Jumps to the middle of each month in turn and notes the time of every frame for holdMs after each jump.
    // Returns { times, maxCells }.
    private const string JumpsScript = """
        async ({ months, holdMs }) => {
            const cells = document.getElementsByClassName('cell');
            const times = [];
            let maxCells = cells.length;
            for (const key of months) {
                const r = document.querySelector(`[data-month="${key}"]`).getBoundingClientRect();
                window.scrollTo({ top: r.top + scrollY + r.height / 2 - innerHeight / 2, behavior: 'instant' });
                const end = performance.now() + holdMs;
                await new Promise(resolve => {
                    function frame(now) {
                        times.push(now);
                        if (times.length % 6 === 0) maxCells = Math.max(maxCells, cells.length);
                        if (now >= end) resolve(); else requestAnimationFrame(frame);
                    }
                    requestAnimationFrame(frame);
                });
            }
            return { times, maxCells };
        }
        """;
}
