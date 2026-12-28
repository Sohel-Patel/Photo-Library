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
/// Step 7 does the same with a big made-up library (<see cref="BigLibraryStep"/>), against the dev server (Debug)
/// and against a Release build on a temporary copy of .devdata (<see cref="PublishedServer"/>), and prints how
/// smooth scrolling is on both.
/// </summary>
public sealed class TimelineCheck : IVisualCheck
{
    public string Name => "2.4";

    public string Description =>
        "Photo grid: months newest first, square thumbnails, only visible ones load, scrolling loads more, videos, a big library on Debug and Release (publishes a Release build), desktop and phone";

    private static readonly (string Name, int Width, int Height, bool IsMobile)[] Sizes =
    [
        ("desktop", 1280, 800, false),
        ("phone", 390, 844, true),
    ];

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

        // ---- 7. A big made-up library: on the dev server (Debug), then on a Release build ----
        var timings = new List<BigLibraryStep.Timing>();
        var debugLink = await api.FindSmallThumbnailLinkAsync(cancellationToken);
        run.Check(debugLink is not null, "the dev library has a photo with a thumbnail (every photo of the big library uses it)");
        if (debugLink is not null)
        {
            await RunBigLibraryAsync(run, run.Server, "Debug", debugLink, timings);
            await RunOnReleaseServerAsync(run, timings, cancellationToken);
        }

        PrintTimings(run, timings);
        run.CheckBrowserErrors();
    }

    private static async Task RunBigLibraryAsync(CheckRun run, Uri server, string build, string smallLink, List<BigLibraryStep.Timing> timings)
    {
        foreach (var size in Sizes)
        {
            var timing = await BigLibraryStep.RunAsync(run, server, $"{size.Name}, {build}", size.Name, size.Width, size.Height, size.IsMobile, smallLink);
            if (timing is not null)
            {
                timings.Add(timing);
            }
        }
    }

    // Publishes a Release build, starts it on a copy of .devdata on a free port, runs step 7 there, then stops it
    // and checks that nothing is left: no process, a free port, no temp folder, and the originals in .devdata unchanged.
    private static async Task RunOnReleaseServerAsync(CheckRun run, List<BigLibraryStep.Timing> timings, CancellationToken cancellationToken)
    {
        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        var devLibrary = Path.Combine(repoRoot, ".devdata");
        var originalsBefore = DescribeFiles(Path.Combine(devLibrary, "library"));

        PublishedServer? release = null;
        try
        {
            release = await PublishedServer.StartAsync(repoRoot, devLibrary, run.Note, cancellationToken);
            run.Check(true, $"Release server started on a copy of .devdata at {release.Address} (Production environment, this computer only)");

            using var http = new HttpClient { BaseAddress = release.Address };
            var releaseApi = await DevApi.LoginAsync(http, run.Credentials, cancellationToken);
            var releaseLink = await releaseApi.FindSmallThumbnailLinkAsync(cancellationToken);
            run.Check(releaseLink is not null, "the Release server signs its own thumbnail link (for the big library there)");
            if (releaseLink is not null)
            {
                await RunBigLibraryAsync(run, release.Address, "Release", releaseLink, timings);
            }
        }
        catch (VisualCheckException ex)
        {
            run.Check(false, ex.Message.StartsWith("Release server did not start", StringComparison.Ordinal) ? ex.Message : $"Release server did not start: {ex.Message}");
        }
        finally
        {
            if (release is not null)
            {
                await release.DisposeAsync();
                run.Check(release.ProcessGone, "Release server stopped (its process tree is gone)");
                run.Check(release.PortFree, $"port {release.Address.Port} is free again");
                run.Check(release.FolderDeleted && !Directory.Exists(release.Copy.Folder), "the temp folder (copy of .devdata and the Release build) is deleted");
            }

            run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "no temp copy of .devdata is left behind");
            run.Check(DescribeFiles(Path.Combine(devLibrary, "library")) == originalsBefore, "the original photos in .devdata did not change");
        }
    }

    // Names, sizes and times of every file in a folder, in one string, to see whether anything changed.
    internal static string DescribeFiles(string folder) =>
        Directory.Exists(folder)
            ? string.Join("\n", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(file => new FileInfo(file))
                .Select(info => $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}"))
            : "";

    private static void PrintTimings(CheckRun run, IReadOnlyList<BigLibraryStep.Timing> timings)
    {
        run.Note("");
        run.Note("Scroll timing, big library (Debug is only printed; Release is judged, the Phase 2 gate):");
        foreach (var timing in timings)
        {
            run.Note($"[{timing.Label}] steady scroll: {timing.Steady}");
            run.Note($"[{timing.Label}] fast jumps:    {timing.Jumps}");
            if (timing.Drag is not null)
            {
                run.Note($"[{timing.Label}] 1,000-photo drag: {timing.Drag}");
            }
        }

        run.Note("");

        // The gate: only the Release build is judged (Debug Blazor is slower and not what people will run).
        var limit = $"at least {FrameStats.MinSmoothFramesPerSecond:0} frames/s and no frame over {FrameStats.MaxSmoothFrameMs:0} ms";
        foreach (var timing in timings.Where(t => t.Label.EndsWith("Release", StringComparison.Ordinal)))
        {
            run.Check(timing.Steady.IsSmooth, $"[{timing.Label}] steady scroll is smooth: {timing.Steady.FramesPerSecond:0.0} frames/s, slowest {timing.Steady.SlowestMs:0} ms ({limit})");
            run.Check(timing.Jumps.IsSmooth, $"[{timing.Label}] fast jumps are smooth: {timing.Jumps.FramesPerSecond:0.0} frames/s, slowest {timing.Jumps.SlowestMs:0} ms ({limit})");
            if (timing.Drag is { } drag)
            {
                run.Check(drag.IsSmooth, $"[{timing.Label}] a drag that selects 1,000 photos is smooth: {drag.FramesPerSecond:0.0} frames/s, slowest {drag.SlowestMs:0} ms ({limit})");
            }
        }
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

        // The web app has no status watch (task 3.4c): no chip, no calm box, nothing from the phone app's "Server is on / off".
        run.Check(await page.Locator("[data-testid=server-chip], [data-testid=server-off-box], .calm-box").CountAsync() == 0,
            $"[{size}] the web app has no \"Server is on / off\" chip and no calm box (only the phone app has them)");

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
        // (step 7, the big made-up library, checks them).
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
            run.Skip($"[{size}] only the near thumbnails load: the dev library is {heightBefore / height:0.0} screens tall, it needs 4 or more (step 7, the big library, checks this)");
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
            run.Skip($"[{size}] scrolling asks for more: the whole dev library was already near the first screen (step 7 checks this)");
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
        var complete = await WaitUntilCountAsync(cells, biggest.Count, timeoutSeconds: 10);
        if (!complete)
        {
            // By design the next page of a month is loaded only when the end of the loaded part is within one screen of the
            // window. A month taller than that stops loading until the person scrolls down through it. So do what a person does.
            var stoppedAt = await cells.CountAsync();
            await ScrollDownThroughAsync(page, biggest.Month, cells, biggest.Count, timeoutSeconds: 30);
            complete = await cells.CountAsync() == biggest.Count;
            run.Note($"[{size}] {LabelOf(biggest.Month)} stopped at {stoppedAt} of {biggest.Count} items until the page was scrolled down through it");
        }

        run.Check(complete, $"[{size}] {LabelOf(biggest.Month)} needs {pagesNeeded} pages of {pageSize}: it shows all {biggest.Count} items (shows {await cells.CountAsync()})");

        await Task.Delay(1000); // a page too many would have been asked for by now
        var requests = pageRequests.Where(query => query.Contains($"month={biggest.Month}", StringComparison.Ordinal)).ToList();
        run.Check(requests.Count == pagesNeeded, $"[{size}] that month was asked for exactly {pagesNeeded} times (asked {requests.Count})");
        run.Check(requests.Count(query => query.Contains("cursor=", StringComparison.Ordinal)) == pagesNeeded - 1,
            $"[{size}] the first page came without a cursor, every other page with the cursor of the page before");
    }

    // Scrolls down through one month, half a screen at a time, until it shows the wanted number of cells or the time is up.
    private static async Task ScrollDownThroughAsync(IPage page, string month, ILocator cells, int wanted, int timeoutSeconds)
    {
        var end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < end && await cells.CountAsync() != wanted)
        {
            await page.EvaluateAsync(
                "month => { const m = document.querySelector(`[data-month='${month}']`); const bottom = m.getBoundingClientRect().bottom; if (bottom > innerHeight) { window.scrollBy(0, Math.min(innerHeight / 2, bottom - innerHeight + 10)); } }",
                month);
            await Task.Delay(200);
        }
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

        // A video with a poster is a picture with a play badge (cell-video-poster); one without is a grey cell with a play icon.
        var videos = pick.Value.Take(200).Where(a => a.Type == "Video").ToList();
        var expectedWithPoster = videos.Count(a => a.Urls.Small is not null);
        var expectedGrey = videos.Count - expectedWithPoster;
        var section = page.Locator($"[data-month='{pick.Key}']");
        await section.ScrollIntoViewIfNeededAsync();
        var posterCells = section.GetByTestId("cell-video-poster");
        var greyCells = section.GetByTestId("cell-video");
        var found = await WaitUntilCountAsync(posterCells, expectedWithPoster, timeoutSeconds: 30)
            && await WaitUntilCountAsync(greyCells, expectedGrey, timeoutSeconds: 30);
        run.Check(found, $"[{size}] {LabelOf(pick.Key)}: {expectedWithPoster} video(s) with a poster and {expectedGrey} grey video cell(s) are shown (shows {await posterCells.CountAsync()} and {await greyCells.CountAsync()})");

        var posterPictures = await posterCells.Locator("img").CountAsync();
        var badges = await posterCells.Locator("svg.play-badge").CountAsync();
        var posterCount = await posterCells.CountAsync();
        run.Check(posterPictures == posterCount && badges == posterCount, $"[{size}] a poster cell has a picture and a play badge ({posterPictures} pictures, {badges} badges, {posterCount} cells)");

        var greyPictures = await greyCells.Locator("img").CountAsync();
        var icons = await greyCells.Locator("svg.play-icon").CountAsync();
        run.Check(greyPictures == 0 && icons == await greyCells.CountAsync(), $"[{size}] a grey video cell has a play icon and no picture ({icons} icons, {greyPictures} pictures)");
        await run.ScreenshotAsync(page, $"3-video-{size}.png");
    }

    // ----- Helpers -----

    private const string VisibleImageCountScript =
        "() => [...document.querySelectorAll('[data-testid=month-cells] img')].filter(i => { const r = i.getBoundingClientRect(); return r.bottom > 0 && r.top < innerHeight; }).length";

    // True when every thumbnail on the screen has loaded a picture (and there is at least one).
    internal const string VisibleImagesAllLoadedScript =
        "() => { const shown = [...document.querySelectorAll('[data-testid=month-cells] img')].filter(i => { const r = i.getBoundingClientRect(); return r.bottom > 0 && r.top < innerHeight; }); return shown.length > 0 && shown.every(i => i.complete && i.naturalWidth > 0); }";

    private static string LabelOf(string month) =>
        DateTime.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    private static Task<bool> HasNoSidewaysScrollAsync(IPage page) =>
        page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth");

    /// <summary>Waits until the script gives true. False after the time is up.</summary>
    internal static async Task<bool> WaitUntilAsync(IPage page, string script, int timeoutSeconds)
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
    internal static async Task<bool> WaitUntilCountAsync(ILocator locator, int count, int timeoutSeconds)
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
    internal static async Task SettleAsync(Func<int> counter)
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
