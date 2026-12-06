using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Timeline;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.4: the photo grid on the home page, on the library of the dev server (.devdata), at desktop and phone size.
/// Months are in the right order with the right counts; the cells are squares in 6 (desktop) or 3 (phone) columns;
/// thumbnails show; only the thumbnails near the screen load; scrolling loads more; a video is a play icon without
/// a picture; the page does not change its height while photos arrive; no console errors.
/// (The big-library and Release-build steps are added in 2.4c.)
/// </summary>
public sealed class TimelineCheck : IVisualCheck
{
    public string Name => "2.4";

    public string Description =>
        "Photo grid: months newest first, square thumbnails, only visible ones load, scrolling loads more, videos, desktop and phone";

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        var buckets = await api!.GetBucketsAsync(cancellationToken);
        if (buckets.Count == 0)
        {
            run.Check(false, "The dev library has photos (it is empty: upload some first)");
            return;
        }

        // What the server says about every photo, to compare with what the page shows.
        var months = new Dictionary<string, IReadOnlyList<AssetSummary>>();
        foreach (var bucket in buckets)
        {
            months[bucket.Month] = await api.GetMonthAsync(bucket.Month, cancellationToken);
        }

        run.Note($"the dev library: {buckets.Count} months, {buckets.Sum(b => b.Count)} photos and videos");

        await CheckSizeAsync(run, "desktop", width: 1280, height: 800, isMobile: false, expectedColumns: 6, api, buckets, months, cancellationToken);
        await CheckSizeAsync(run, "phone", width: 390, height: 844, isMobile: true, expectedColumns: 3, api, buckets, months, cancellationToken);

        run.CheckBrowserErrors();
    }

    private static async Task CheckSizeAsync(
        CheckRun run, string size, int width, int height, bool isMobile, int expectedColumns,
        DevApi api, IReadOnlyList<TimelineBucket> buckets, Dictionary<string, IReadOnlyList<AssetSummary>> months,
        CancellationToken cancellationToken)
    {
        var page = await run.NewPageAsync(width, height, isMobile);

        // Count what the page asks the server for.
        var smallThumbnails = 0;
        var pageRequests = new ConcurrentQueue<string>();
        page.Request += (_, request) =>
        {
            var path = new Uri(request.Url).AbsolutePath;
            if (path.StartsWith("/api/v1/files/", StringComparison.Ordinal) && path.EndsWith("/small", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref smallThumbnails);
            }
            else if (path == "/api/v1/assets")
            {
                pageRequests.Enqueue(new Uri(request.Url).Query);
            }
        };

        await PageLogin.LoginAsync(run, page);

        // ---- 1. Months: order, names and counts ----
        await page.GetByTestId("month-label").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        var newestFirst = buckets.Select(b => b.Month).SequenceEqual(buckets.Select(b => b.Month).OrderByDescending(m => m, StringComparer.Ordinal));
        run.Check(newestFirst, $"[{size}] the server lists the months newest first");

        var labels = await page.GetByTestId("month-label").AllInnerTextsAsync();
        var expectedLabels = buckets.Select(b => LabelOf(b.Month)).ToList();
        run.Check(labels.SequenceEqual(expectedLabels), $"[{size}] the page shows all {expectedLabels.Count} months in the same order (first: \"{labels.FirstOrDefault()}\", last: \"{labels.LastOrDefault()}\")");

        var counts = await page.GetByTestId("month-count").AllInnerTextsAsync();
        var expectedCounts = buckets.Select(b => b.Count == 1 ? "1 item" : $"{b.Count} items").ToList();
        run.Check(counts.SequenceEqual(expectedCounts), $"[{size}] each month header shows its number of items");

        // ---- 2. The first screen: thumbnails show, in squares, in the right number of columns ----
        await page.Locator("[data-testid=month-cells] img").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        var allShown = await WaitUntilAsync(page, VisibleImagesAllLoadedScript, timeoutSeconds: 30);
        var visibleImages = await page.EvaluateAsync<int>(VisibleImageCountScript);
        run.Check(allShown && visibleImages > 0, $"[{size}] the {visibleImages} thumbnails on the first screen are loaded and show a picture");

        var columns = await page.EvaluateAsync<int>(
            "() => getComputedStyle(document.querySelector('[data-testid=month-cells]')).gridTemplateColumns.split(' ').length");
        run.Check(columns == expectedColumns, $"[{size}] the grid has {columns} columns (expected {expectedColumns})");

        var cell = await page.Locator("[data-testid=month-cells] .cell").First.BoundingBoxAsync();
        run.Check(cell is not null && Math.Abs(cell.Width - cell.Height) <= 1, $"[{size}] the cells are squares ({cell?.Width:0.#} x {cell?.Height:0.#} px)");
        run.Check(await HasNoSidewaysScrollAsync(page), $"[{size}] nothing sticks out to the side");
        await run.ScreenshotAsync(page, $"1-top-{size}.png");

        // ---- 3. Only what is near the screen is loaded ----
        await SettleAsync(() => smallThumbnails + pageRequests.Count);
        var readyTotal = months.Values.Sum(items => items.Count(a => a.Urls.Small is not null));
        var heightBefore = await page.EvaluateAsync<double>("() => document.documentElement.scrollHeight");

        // "Only the near ones load" can only be seen when the library is much taller than the screen plus the
        // one screen of margin above and below it. A short library is all "near", so these steps are skipped
        // (and the big-library step of 2.4c checks them).
        var longLibrary = heightBefore >= height * 4;
        var lastMonth = buckets[^1].Month;
        if (longLibrary)
        {
            run.Check(smallThumbnails < readyTotal / 2, $"[{size}] only {smallThumbnails} of {readyTotal} thumbnails were asked for on the first screen");
            run.Check(pageRequests.Count < buckets.Count, $"[{size}] only {pageRequests.Count} of {buckets.Count} months were loaded on the first screen");
            var lastMonthLoaded = await page.Locator($"[data-month='{lastMonth}'] [data-testid=month-cells]").CountAsync();
            run.Check(lastMonthLoaded == 0, $"[{size}] the oldest month ({LabelOf(lastMonth)}) is still an empty block");
        }
        else
        {
            run.Skip($"[{size}] only the near thumbnails load: the dev library is {heightBefore / height:0.0} screens tall, it needs 4 or more (the big-library step of 2.4c checks this)");
        }

        // ---- 4. Scrolling loads more ----
        var pagesBefore = pageRequests.Count;
        var thumbnailsBefore = smallThumbnails;
        var reachedBottom = await ScrollToBottomAsync(page);
        run.Check(reachedBottom, $"[{size}] scrolled to the bottom of the page");

        var lastCells = page.Locator($"[data-month='{lastMonth}'] .cell");
        var expectedLast = buckets[^1].Count;
        var lastComplete = await WaitUntilCountAsync(lastCells, expectedLast, timeoutSeconds: 30);
        run.Check(lastComplete, $"[{size}] at the bottom the oldest month shows all its {expectedLast} items (shows {await lastCells.CountAsync()})");
        if (longLibrary)
        {
            run.Check(pageRequests.Count > pagesBefore && smallThumbnails > thumbnailsBefore,
                $"[{size}] scrolling asked for more: {pageRequests.Count - pagesBefore} more month pages, {smallThumbnails - thumbnailsBefore} more thumbnails");
        }
        else
        {
            run.Skip($"[{size}] scrolling asks for more: the whole dev library was already near the first screen");
        }

        var lastShown = await WaitUntilAsync(page, VisibleImagesAllLoadedScript, timeoutSeconds: 30);
        run.Check(lastShown, $"[{size}] the thumbnails at the bottom are loaded and show a picture");
        await run.ScreenshotAsync(page, $"2-bottom-{size}.png");

        // The page was as tall before as it is now: nothing jumped while photos arrived.
        var heightAfter = await page.EvaluateAsync<double>("() => document.documentElement.scrollHeight");
        run.Note($"page height: {heightBefore:0} px before scrolling, {heightAfter:0} px after");
        run.Check(Math.Abs(heightAfter - heightBefore) <= heightBefore * 0.005, $"[{size}] the page height did not change while photos loaded (within 0.5 %)");
        run.Check(await HasNoSidewaysScrollAsync(page), $"[{size}] after scrolling nothing sticks out to the side");

        // ---- 5. A month with more than one page ----
        await CheckManyPagesAsync(run, page, size, api, buckets, pageRequests, cancellationToken);

        // ---- 6. Videos: a play icon, no picture ----
        await CheckVideoAsync(run, page, size, months);
    }

    // The biggest month, if it needs more than one page: every page was asked for exactly once, with the cursor of the page before.
    private static async Task CheckManyPagesAsync(
        CheckRun run, IPage page, string size, DevApi api, IReadOnlyList<TimelineBucket> buckets,
        ConcurrentQueue<string> pageRequests, CancellationToken cancellationToken)
    {
        var biggest = buckets.MaxBy(b => b.Count)!;
        var first = await api.GetFirstPageAsync(biggest.Month, cancellationToken);
        if (first.NextCursor is null)
        {
            run.Skip($"[{size}] a month with several pages: no month has more than one page of {first.Items.Count}. Start the server with --AssetPageSize 5 to test this");
            return;
        }

        var pageSize = first.Items.Count;
        var pagesNeeded = (biggest.Count + pageSize - 1) / pageSize;
        var cells = page.Locator($"[data-month='{biggest.Month}'] .cell");
        await page.Locator($"[data-month='{biggest.Month}']").ScrollIntoViewIfNeededAsync();
        var complete = await WaitUntilCountAsync(cells, biggest.Count, timeoutSeconds: 30);
        run.Check(complete, $"[{size}] {LabelOf(biggest.Month)} needs {pagesNeeded} pages of {pageSize}: it shows all {biggest.Count} items (shows {await cells.CountAsync()})");

        await Task.Delay(1000); // a page too many would have been asked for by now
        var requests = pageRequests.Where(query => query.Contains($"month={biggest.Month}", StringComparison.Ordinal)).ToList();
        run.Check(requests.Count == pagesNeeded, $"[{size}] that month was asked for exactly {pagesNeeded} times (asked {requests.Count})");
        run.Check(requests.Count(query => query.Contains("cursor=", StringComparison.Ordinal)) == pagesNeeded - 1,
            $"[{size}] the first page came without a cursor, every other page with the cursor of the page before");
    }

    private static async Task CheckVideoAsync(CheckRun run, IPage page, string size, Dictionary<string, IReadOnlyList<AssetSummary>> months)
    {
        // A month whose first page (200 items) holds a video.
        var pick = months.FirstOrDefault(m => m.Value.Take(200).Any(a => a.Type == "Video"));
        if (pick.Key is null)
        {
            run.Skip($"[{size}] videos: the dev library has no video in the first page of a month");
            return;
        }

        var expectedVideos = pick.Value.Take(200).Count(a => a.Type == "Video");
        var section = page.Locator($"[data-month='{pick.Key}']");
        await section.ScrollIntoViewIfNeededAsync();
        var videoCells = section.GetByTestId("cell-video");
        var found = await WaitUntilCountAsync(videoCells, expectedVideos, timeoutSeconds: 30);
        run.Check(found, $"[{size}] {LabelOf(pick.Key)}: {expectedVideos} video cell(s) are shown (shows {await videoCells.CountAsync()})");

        var pictures = await videoCells.Locator("img").CountAsync();
        var icons = await videoCells.Locator("svg.play-icon").CountAsync();
        run.Check(pictures == 0 && icons == await videoCells.CountAsync(), $"[{size}] a video cell has a play icon and no picture ({icons} icons, {pictures} pictures)");
        await run.ScreenshotAsync(page, $"3-video-{size}.png");
    }

    // ----- Helpers -----

    private const string VisibleImageCountScript =
        "() => [...document.querySelectorAll('[data-testid=month-cells] img')].filter(i => { const r = i.getBoundingClientRect(); return r.bottom > 0 && r.top < innerHeight; }).length";

    // True when every thumbnail on the screen has loaded a picture (and there is at least one).
    private const string VisibleImagesAllLoadedScript =
        "() => { const shown = [...document.querySelectorAll('[data-testid=month-cells] img')].filter(i => { const r = i.getBoundingClientRect(); return r.bottom > 0 && r.top < innerHeight; }); return shown.length > 0 && shown.every(i => i.complete && i.naturalWidth > 0); }";

    private static string LabelOf(string month) =>
        DateTime.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    private static Task<bool> HasNoSidewaysScrollAsync(IPage page) =>
        page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth");

    /// <summary>Waits until the script gives true. False after the time is up.</summary>
    private static async Task<bool> WaitUntilAsync(IPage page, string script, int timeoutSeconds)
    {
        try
        {
            await page.WaitForFunctionAsync(script, null, new PageWaitForFunctionOptions { Timeout = timeoutSeconds * 1000 });
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Waits until the locator finds exactly this many elements. False after the time is up.</summary>
    private static async Task<bool> WaitUntilCountAsync(ILocator locator, int count, int timeoutSeconds)
    {
        var end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < end)
        {
            if (await locator.CountAsync() == count)
            {
                return true;
            }

            await Task.Delay(200);
        }

        return await locator.CountAsync() == count;
    }

    /// <summary>Waits until the number has not changed for one second (the page has stopped asking the server for things).</summary>
    private static async Task SettleAsync(Func<int> counter)
    {
        var last = -1;
        var quiet = 0;
        for (var i = 0; i < 100 && quiet < 5; i++)
        {
            await Task.Delay(200);
            var now = counter();
            quiet = now == last ? quiet + 1 : 0;
            last = now;
        }
    }

    /// <summary>Scrolls down in steps of 80 % of the screen, like a person with a mouse wheel or a finger. False if it never arrives.</summary>
    private static async Task<bool> ScrollToBottomAsync(IPage page)
    {
        for (var step = 0; step < 600; step++)
        {
            await page.EvaluateAsync("() => window.scrollBy(0, window.innerHeight * 0.8)");
            await page.WaitForTimeoutAsync(60);
            if (await page.EvaluateAsync<bool>("() => Math.ceil(window.scrollY + window.innerHeight) >= document.documentElement.scrollHeight - 2"))
            {
                return true;
            }
        }

        return false;
    }
}
