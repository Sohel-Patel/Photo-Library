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
/// It measures how smooth scrolling is (<see cref="FrameStats"/>): printed, not judged, until we choose a limit.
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

    /// <summary>The scroll timing of one size on one server.</summary>
    public sealed record Timing(string Label, FrameStats Steady, FrameStats Jumps);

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

        await PageLogin.LoginAsync(run, page, server);

        // ---- All months are there, and the page is as tall as the made-up library needs ----
        var labels = page.GetByTestId("month-label");
        var allMonths = await TimelineCheck.WaitUntilCountAsync(labels, Months, timeoutSeconds: 30);
        run.Check(allMonths, $"[{label}] big library: the page shows all {Months} months ({fake.TotalItems:N0} items)");
        if (!allMonths)
        {
            return null;
        }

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

        await page.Context.CloseAsync();
        return new Timing(label, steady.Stats, jumps.Stats);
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
