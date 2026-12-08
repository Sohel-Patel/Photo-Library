using System.Collections.Concurrent;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Assets;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 2.5: the photo viewer, on the library of the dev server (.devdata), at desktop (1280 x 800, mouse and keys) and
/// phone size (390 x 844, touch). What the page shows is compared with what the API says, every month in grid order:
/// the clicked photo opens (small thumbnail, then the preview, never the original of a photo), Next and Previous walk
/// through the whole library in the same order over every month border (keys or swipe, and buttons), Download gives the
/// original with its real name and size, a video plays and jumps (Range request, 206), closing (button, Esc, Back)
/// brings back the same scroll position and the focus on the cell, the page behind does not scroll, no console errors.
/// </summary>
public sealed partial class ViewerCheck : IVisualCheck
{
    public string Name => "2.5";

    public string Description =>
        "Photo viewer: open, next/previous over all months (keys, swipe, buttons), download, video (plays, swipes), close and Back, same place in the grid, desktop and phone";

    private sealed record Size(string Name, int Width, int Height, bool IsMobile);

    private sealed record Item(string Month, AssetSummary Asset)
    {
        public string Id => Asset.Id.ToString("D");

        public bool IsVideo => Asset.Type == "Video";
    }

    /// <summary>One browser page of one size, with what it asked the server for.</summary>
    private sealed class Ctx(CheckRun run, IPage page, Size size, ICDPSession? cdp)
    {
        public CheckRun Run => run;

        public IPage Page => page;

        public Size Size => size;

        public ICDPSession? Cdp => cdp;

        public bool Phone => size.IsMobile;

        public ConcurrentQueue<string> PhotoOriginalRequests { get; } = new();

        public ConcurrentQueue<(string Path, int Status)> Answers { get; } = new();

        public void Check(bool ok, string step) => run.Check(ok, $"[{size.Name}] {step}");
    }

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        // Every item of the library in the order of the grid: months newest first, inside a month newest first.
        var order = new List<Item>();
        foreach (var bucket in await api!.GetBucketsAsync(cancellationToken))
        {
            order.AddRange((await api.GetMonthAsync(bucket.Month, cancellationToken)).Select(asset => new Item(bucket.Month, asset)));
        }

        if (order.Count < 3 || order.Select(item => item.Month).Distinct().Count() < 2)
        {
            run.Check(false, "The dev library has at least 3 items in at least 2 months (upload some first)");
            return;
        }

        run.Note($"the dev library: {order.Select(item => item.Month).Distinct().Count()} months, {order.Count} items, {order.Count(item => item.IsVideo)} video(s)");

        await CheckSizeAsync(run, new Size("desktop", 1280, 800, false), order);
        await CheckSizeAsync(run, new Size("phone", 390, 844, true), order);
        run.CheckBrowserErrors();
    }

    private static async Task CheckSizeAsync(CheckRun run, Size size, List<Item> order)
    {
        var page = await run.NewPageAsync(size.Width, size.Height, size.IsMobile);
        var cdp = size.IsMobile ? await page.Context.NewCDPSessionAsync(page) : null;
        var ctx = new Ctx(run, page, size, cdp);

        var photoOriginals = order.Where(item => !item.IsVideo).Select(item => PathOf(item.Asset.Urls.Original)).ToHashSet(StringComparer.Ordinal);
        page.Request += (_, request) =>
        {
            var path = PathOf(request.Url);
            if (photoOriginals.Contains(path))
            {
                ctx.PhotoOriginalRequests.Enqueue(path);
            }
        };
        page.Response += (_, response) => ctx.Answers.Enqueue((PathOf(response.Url), response.Status));

        await PageLogin.LoginAsync(run, page);

        // Only for hunting a failure of the slide steps (task 3.3e), the tap steps (task 3.3f-1) or the zoom step (3.3f-2); a formal run has all the steps.
        if (Environment.GetEnvironmentVariable("PL_CHECK_25_ONLY_SLIDES") == "1")
        {
            await SlidesStepAsync(ctx, order);
            return;
        }

        if (Environment.GetEnvironmentVariable("PL_CHECK_25_ONLY_TAPS") == "1")
        {
            await TapsStepAsync(ctx, order);
            return;
        }

        if (Environment.GetEnvironmentVariable("PL_CHECK_25_ONLY_ZOOM") == "1")
        {
            await ZoomStepAsync(ctx, order);
            return;
        }

        await OpenStepAsync(ctx, order);
        await WalkStepAsync(ctx, order);
        await DownloadStepAsync(ctx, order);
        await VideoStepAsync(ctx, order);
        await CloseStepAsync(ctx, order);
        await NoScrollStepAsync(ctx, order);
        await SlidesStepAsync(ctx, order);
        await TapsStepAsync(ctx, order);
        await ZoomStepAsync(ctx, order);
    }

    // ---- 1. Open ----
    private static async Task OpenStepAsync(Ctx c, List<Item> order)
    {
        await ReloadGridAsync(c);
        var ready = order.Where(item => !item.IsVideo && item.Asset.Urls.Preview is not null).ToList();
        c.Check(ready.Count > 0, "the dev library has a photo with a preview");
        if (ready.Count == 0)
        {
            return;
        }

        var y = await ScrollGridAsync(c, 250);
        var id = await FindVisibleCellAsync(c, ready.Select(item => item.Id));
        c.Check(id is not null, $"a photo with a preview is fully on the screen (grid scrolled to {y:0} px)");
        if (id is null)
        {
            return;
        }

        var item = ready.Single(candidate => candidate.Id == id);
        var originalsBefore = c.PhotoOriginalRequests.Count;
        await OpenAsync(c, id);

        c.Check(await ShownIdAsync(c) == id, "the viewer shows the photo that was clicked");
        c.Check(PathOf(await c.Page.GetByTestId("viewer-small").GetAttributeAsync("src") ?? "") == PathOf(item.Asset.Urls.Small!),
            "the small thumbnail of that photo is shown first");

        var preview = c.Page.GetByTestId("viewer-preview");
        c.Check(PathOf(await preview.GetAttributeAsync("src") ?? "") == PathOf(item.Asset.Urls.Preview!), "the preview link is that photo's preview link");
        var loaded = await TimelineCheck.WaitUntilAsync(c.Page,
            "() => { const i = document.querySelector('[data-testid=viewer-preview]'); return !!i && i.complete && i.naturalWidth > 0; }", timeoutSeconds: 20);
        c.Check(loaded, "the preview picture has loaded and shows a picture");
        c.Check(await ScrollYAsync(c) == y, "the grid behind did not move");
        c.Check(c.PhotoOriginalRequests.Count == originalsBefore, "no original file of a photo was asked for");
        await c.Run.ScreenshotAsync(c.Page, $"1-open-{c.Size.Name}.png");
    }

    // ---- 2. Next and previous: the whole library, both ways ----
    private static async Task WalkStepAsync(Ctx c, List<Item> order)
    {
        await ReloadGridAsync(c);
        await ScrollGridAsync(c, 0);
        var originalsBefore = c.PhotoOriginalRequests.Count;

        await OpenAsync(c, order[0].Id);
        c.Check(await ShownIdAsync(c) == order[0].Id, "the newest item opens");
        c.Check(await c.Page.GetByTestId("viewer-previous").CountAsync() == 0, "the newest item has no Previous button");
        c.Check(await c.Page.GetByTestId("viewer-next").CountAsync() == 1, "the newest item has a Next button");

        // Task 3.3e: a touch screen has no arrow buttons (it swipes); a computer with a mouse keeps them.
        await ArrowsStateAsync(c, "the first item");

        // Forward: keys (desktop) or swipes (phone) on even steps, buttons on odd steps (desktop only: on the phone every step is a swipe).
        var ok = true;
        var borders = 0;
        for (var k = 1; k < order.Count && ok; k++)
        {
            // On the phone a swipe works on a video too (task 2.7a). On the desktop the arrow keys stay with a focused video.
            ok = await MoveAsync(c, forward: true, byGesture: UsesGesture(c, k, order[k - 1]), expectedId: order[k].Id);
            if (!ok)
            {
                c.Run.Note($"stopped at item {k + 1} of {order.Count}: the viewer shows item {await PositionAsync(c, order)}");
            }

            borders += order[k].Month == order[k - 1].Month ? 0 : 1;
        }

        var how = c.Phone ? "swipes" : "Right key and buttons";
        c.Check(ok, $"Next ({how}) walks through all {order.Count} items in the order of the server, over {borders} month borders");
        c.Check(await c.Page.GetByTestId("viewer-next").CountAsync() == 0, "the oldest item has no Next button");
        c.Check(await c.Page.GetByTestId("viewer-previous").CountAsync() == 1, "the oldest item has a Previous button");
        await c.Run.ScreenshotAsync(c.Page, $"2-next-{c.Size.Name}.png");

        // And back to the newest.
        ok = true;
        for (var k = order.Count - 2; k >= 0 && ok; k--)
        {
            ok = await MoveAsync(c, forward: false, byGesture: UsesGesture(c, k, order[k + 1]), expectedId: order[k].Id);
            if (!ok)
            {
                c.Run.Note($"stopped at item {k + 1} of {order.Count}: the viewer shows item {await PositionAsync(c, order)}");
            }
        }

        how = c.Phone ? "swipes" : "Left key and buttons";
        c.Check(ok, $"Previous ({how}) walks back through all {order.Count} items in the opposite order");
        c.Check(await c.Page.GetByTestId("viewer-previous").CountAsync() == 0, "back at the newest item the Previous button is gone");
        c.Check(await HashAsync(c) == "#viewer", "walking added no history entry (the address still ends in #viewer, one Back closes)");
        c.Check(c.PhotoOriginalRequests.Count == originalsBefore, "no original file of a photo was asked for while walking");
        await c.Run.ScreenshotAsync(c.Page, $"2-previous-{c.Size.Name}.png");
    }

    // ---- 3. Download ----
    private static async Task DownloadStepAsync(Ctx c, List<Item> order)
    {
        await ReloadGridAsync(c);
        var y = await ScrollGridAsync(c, 250);
        var photos = order.Where(item => !item.IsVideo).ToList();
        var id = await FindVisibleCellAsync(c, photos.Select(item => item.Id));
        c.Check(id is not null, "a photo is on the screen to download");
        if (id is null)
        {
            return;
        }

        var item = photos.Single(candidate => candidate.Id == id);
        await OpenAsync(c, id);

        var download = await c.Page.RunAndWaitForDownloadAsync(() => c.Page.GetByTestId("viewer-download").ClickAsync());
        c.Check(download.SuggestedFilename == item.Asset.OriginalFileName, $"the download has the real file name ({item.Asset.OriginalFileName})");
        var path = await download.PathAsync();
        var failure = await download.FailureAsync();
        var length = path is not null && failure is null ? new FileInfo(path).Length : -1;
        c.Check(length == item.Asset.SizeBytes, $"the downloaded file has the size of the original ({item.Asset.SizeBytes:N0} bytes, got {length:N0})");
        c.Check(await ViewerIsOpenAsync(c) && await ShownIdAsync(c) == id && await ScrollYAsync(c) == y, "the viewer stays open on the same photo and the grid did not move");
        await c.Run.ScreenshotAsync(c.Page, $"3-download-{c.Size.Name}.png");
    }

    // ---- 4. Video ----
    private static async Task VideoStepAsync(Ctx c, List<Item> order)
    {
        var video = order.FirstOrDefault(item => item.IsVideo);
        if (video is null)
        {
            c.Run.Skip($"[{c.Size.Name}] video: the dev library has no video");
            return;
        }

        await ReloadGridAsync(c);
        await c.Page.Locator($"[data-month='{video.Month}']").ScrollIntoViewIfNeededAsync();
        var cell = c.Page.Locator($"[data-testid=timeline] [data-asset='{video.Id}']");
        c.Check(await TimelineCheck.WaitUntilCountAsync(cell, 1, timeoutSeconds: 30), "the video's cell is in the grid");
        await OpenAsync(c, video.Id);

        var videoElement = "document.querySelector('[data-testid=viewer-video]')";
        var ready = await TimelineCheck.WaitUntilAsync(c.Page, $"() => {{ const v = {videoElement}; return !!v && v.readyState >= 1 && isFinite(v.duration); }}", timeoutSeconds: 30);
        c.Check(ready, "the video loads its length");
        if (!ready)
        {
            return;
        }

        // A video with a poster shows it before Play: the preview is the video's poster, the small picture its background.
        if (video.Asset.Urls.Preview is { } previewLink)
        {
            var poster = await c.Page.EvaluateAsync<string>($"() => {videoElement}.getAttribute('poster') ?? ''");
            var background = await c.Page.EvaluateAsync<string>($"() => getComputedStyle({videoElement}).backgroundImage");
            c.Check(PathOf(poster) == PathOf(previewLink), "the video's poster is its preview link");
            c.Check(video.Asset.Urls.Small is { } small && background.Contains(PathOf(small), StringComparison.Ordinal), "the video's background is its small poster");
            var posterLoaded = await c.Page.EvaluateAsync<bool>(
                $"async () => {{ const r = await fetch({videoElement}.getAttribute('poster')); return r.ok && r.headers.get('content-type') === 'image/webp'; }}");
            c.Check(posterLoaded, "the poster link answers 200 with a WebP picture");
        }
        else
        {
            c.Check(await c.Page.EvaluateAsync<bool>($"() => !{videoElement}.hasAttribute('poster')"), "a video without a poster has no poster attribute");
        }

        var duration = await c.Page.EvaluateAsync<double>($"() => {videoElement}.duration");
        if (video.Asset.DurationSeconds is { } expected)
        {
            c.Check(Math.Abs(duration - expected) <= Math.Max(1, expected * 0.1), $"the video is {duration:0.0} s long (the server says {expected:0.0} s)");
        }
        else
        {
            c.Check(duration > 0, $"the video is {duration:0.0} s long (the server does not know the length)");
        }

        await c.Page.EvaluateAsync($"async () => {{ const v = {videoElement}; v.muted = true; await v.play(); }}");
        var playing = await TimelineCheck.WaitUntilAsync(c.Page, $"() => {videoElement}.currentTime > 0.3", timeoutSeconds: 20);
        c.Check(playing, "the video plays (the time goes up)");

        var middle = duration / 2;
        var reached = await c.Page.EvaluateAsync<double>(
            $"() => new Promise(done => {{ const v = {videoElement}; v.addEventListener('seeked', () => done(v.currentTime), {{ once: true }}); v.currentTime = v.duration / 2; }})");
        c.Check(Math.Abs(reached - middle) <= 1.5, $"the video jumps to the middle ({reached:0.0} s of {duration:0.0} s)");

        var videoPath = PathOf(video.Asset.Urls.Original);
        c.Check(c.Answers.Any(answer => answer.Path == videoPath && answer.Status == 206), "the server answered a Range request for the video with 206");

        // Arrow keys on the video itself stay with the video: the viewer does not change item.
        await c.Page.EvaluateAsync($"() => {videoElement}.focus()");
        await c.Page.Keyboard.PressAsync("ArrowRight");
        await c.Page.Keyboard.PressAsync("ArrowLeft");
        await c.Page.WaitForTimeoutAsync(600);
        c.Check(await ShownIdAsync(c) == video.Id, "arrow keys on the focused video do not change the item");
        await c.Page.EvaluateAsync($"() => {videoElement}.pause()");
        await c.Run.ScreenshotAsync(c.Page, $"4-video-{c.Size.Name}.png");

        await VideoSwipesAsync(c, order, video);
    }

    private const string VideoElementScript = "document.querySelector('[data-testid=viewer-video]')";

    // ---- 4b. Swipe on a video (task 2.7a) ----
    // A finger on the PICTURE of a video swipes (paused or playing). A finger that goes down in the bottom zone (the control
    // bar: seek bar, volume) belongs to the video. A swipe that starts on the picture and ends over the bar still swipes.
    // The mouse never swipes. The video is open (and paused) when this starts, and again when it ends.
    private static async Task VideoSwipesAsync(Ctx c, List<Item> order, Item video)
    {
        var index = order.IndexOf(video);
        var neighbourIsNext = index + 1 < order.Count;
        var neighbour = order[neighbourIsNext ? index + 1 : index - 1];
        var width = c.Size.Width;
        var pictureY = c.Size.Height * 0.65; // the same height the walk uses: away from the buttons at the sides

        if (!c.Phone)
        {
            // A mouse drag over the video picture does nothing (a mouse does not swipe).
            await c.Page.Mouse.MoveAsync(width * 0.8f, (float)pictureY);
            await c.Page.Mouse.DownAsync();
            await c.Page.Mouse.MoveAsync(width * 0.2f, (float)pictureY, new MouseMoveOptions { Steps = 8 });
            await c.Page.Mouse.UpAsync();
            await c.Page.WaitForTimeoutAsync(800);
            c.Check(await ShownIdAsync(c) == video.Id, "a mouse drag across a video does not change the item");

            // A click on the picture still plays and pauses (the browser does that; our swipe code must not get in its way).
            await WaitVideoReadyAsync(c);
            await c.Page.EvaluateAsync($"() => {{ const v = {VideoElementScript}; v.muted = true; v.pause(); }}");
            var picture = new LocatorClickOptions { Position = new Position { X = (float)(width * 0.5), Y = (float)(c.Size.Height * 0.45) } };
            await c.Page.GetByTestId("viewer-video").ClickAsync(picture);
            c.Check(await TimelineCheck.WaitUntilAsync(c.Page, $"() => !{VideoElementScript}.paused", timeoutSeconds: 10), "a click on the picture of a video still starts it");
            await c.Page.GetByTestId("viewer-video").ClickAsync(picture);
            c.Check(await TimelineCheck.WaitUntilAsync(c.Page, $"() => {VideoElementScript}.paused", timeoutSeconds: 10), "a second click pauses it again");
            c.Check(await ShownIdAsync(c) == video.Id, "clicking on the video does not change the item");
            return;
        }

        var bottom = await c.Page.EvaluateAsync<double>($"() => {VideoElementScript}.getBoundingClientRect().bottom");
        var barY = bottom - 30; // inside the bottom 64 px of the video

        // Sideways swipe: to the neighbour the way it lies (left = next, right = previous), back the other way.
        Task SwipeToNeighbourAsync(double fromY, double toY) =>
            SwipeAsync(c, width * (neighbourIsNext ? 0.8 : 0.2), fromY, width * (neighbourIsNext ? 0.2 : 0.8), toY);
        Task SwipeBackAsync() =>
            SwipeAsync(c, width * (neighbourIsNext ? 0.2 : 0.8), pictureY, width * (neighbourIsNext ? 0.8 : 0.2), pictureY);

        // Goes to the neighbour (and checks it), comes back (and checks it), waits until the video is there again.
        async Task SwipeAwayAndBackAsync(double fromY, double toY, string what)
        {
            await SwipeToNeighbourAsync(fromY, toY);
            c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == neighbour.Id, seconds: 10), $"swipe on a video: {what} goes to the next item");
            await SwipeBackAsync();
            c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == video.Id, seconds: 10), $"swipe back: the video is shown again after {what}");
            await WaitVideoReadyAsync(c);
        }

        // 1. On the picture, paused.
        await SwipeAwayAndBackAsync(pictureY, pictureY, "a swipe on the picture of a paused video");

        // 2. On the picture, while it plays.
        await c.Page.EvaluateAsync($"async () => {{ const v = {VideoElementScript}; v.muted = true; await v.play(); }}");
        c.Check(await TimelineCheck.WaitUntilAsync(c.Page, $"() => {VideoElementScript}.currentTime > 0.3", timeoutSeconds: 20), "the video plays before the swipe");
        await SwipeAwayAndBackAsync(pictureY, pictureY, "a swipe on the picture of a playing video");

        // 3. Starting in the bar zone: the item stays, and the video is still there.
        await SwipeToNeighbourAsync(barY, barY);
        await c.Page.WaitForTimeoutAsync(1000);
        c.Check(await ShownIdAsync(c) == video.Id, "a swipe that starts in the control bar zone of a video does not change the item");

        // 4. Starting on the picture, ending over the bar: still a swipe.
        await SwipeAwayAndBackAsync(bottom - 64 - 24, bottom - 20, "a swipe from the picture into the bar");

        // 5. A tap on the picture is not a swipe: the item stays. (Chrome on a phone does not play or pause on a tap on the
        // picture, with or without our swipe code, so only "the item stays" is checked here. A click with the mouse does
        // play and pause: that is checked in the desktop part above.)
        await WaitVideoReadyAsync(c);
        await c.Page.GetByTestId("viewer-video").TapAsync(new LocatorTapOptions { Position = new Position { X = (float)(width * 0.5), Y = (float)pictureY } });
        await c.Page.WaitForTimeoutAsync(800);
        c.Check(await ShownIdAsync(c) == video.Id, "a tap on the picture of a video does not change the item");
        await c.Page.EvaluateAsync($"() => {VideoElementScript}.pause()");
        await c.Run.ScreenshotAsync(c.Page, $"4b-video-swipes-{c.Size.Name}.png");
    }

    private static Task<bool> WaitVideoReadyAsync(Ctx c) =>
        TimelineCheck.WaitUntilAsync(c.Page,
            $"() => {{ const v = {VideoElementScript}; return !!v && v.readyState >= 1 && isFinite(v.duration); }}", timeoutSeconds: 30);

    // ---- 5. Close and come back to the same place ----
    private static async Task CloseStepAsync(Ctx c, List<Item> order)
    {
        await ReloadGridAsync(c);
        var y0 = await ScrollGridAsync(c, 250);
        if (y0 == 0)
        {
            c.Run.Note($"[{c.Size.Name}] the dev library is too short to scroll: \"same scroll position\" is only checked at 0");
        }

        var ids = order.Select(item => item.Id).ToList();
        var ways = new List<(string Name, Func<Task> Close)>();
        if (!c.Phone)
        {
            ways.Add(("Esc", () => c.Page.Keyboard.PressAsync("Escape")));
        }

        ways.Add(("the Close button", async () => await PressAsync(c, c.Page.GetByTestId("viewer-close"))));
        ways.Add(("the Back button", async () => await c.Page.GoBackAsync()));

        foreach (var (name, close) in ways)
        {
            var id = await FindVisibleCellAsync(c, ids);
            if (id is null)
            {
                c.Check(false, $"a cell is fully on the screen to open ({name})");
                continue;
            }

            await OpenAsync(c, id);
            await close();
            var closed = await WaitUntilAsync(async () => !await ViewerIsOpenAsync(c));
            var focused = await WaitUntilAsync(async () => await FocusedAssetAsync(c) == id);
            c.Check(closed, $"closing with {name}: the viewer is gone");
            c.Check(await ScrollYAsync(c) == y0, $"closing with {name}: the grid is exactly where it was ({await ScrollYAsync(c):0} px, was {y0:0} px)");
            c.Check(focused, $"closing with {name}: the clicked cell has the keyboard focus");
            c.Check(!(await c.Page.EvaluateAsync<string>("location.href")).Contains('#'), $"closing with {name}: the address has no #viewer");
        }

        // After Back, Forward must not open a viewer with nothing in it.
        await c.Page.GoForwardAsync();
        await c.Page.WaitForTimeoutAsync(800);
        c.Check(!await ViewerIsOpenAsync(c) && !(await c.Page.EvaluateAsync<string>("location.href")).Contains('#') && await ScrollYAsync(c) == y0,
            "Forward after Back does not open the viewer, the address stays clean and the grid does not move");

        // Go on to a photo of another month that is not on the screen, then close: the grid scrolls to it.
        await ReloadGridAsync(c);
        await ScrollGridAsync(c, 0);
        await OpenAsync(c, order[0].Id);
        var offscreen = -1;
        for (var k = 1; k < order.Count; k++)
        {
            if (!await MoveAsync(c, forward: true, byGesture: false, expectedId: order[k].Id))
            {
                break;
            }

            if (order[k].Month != order[0].Month && await CellPlaceAsync(c, order[k].Id) == "off")
            {
                offscreen = k;
                break;
            }
        }

        if (offscreen < 0)
        {
            c.Run.Skip($"[{c.Size.Name}] closing on a photo that is off the screen: no photo of another month is off the screen (the dev library is short)");
            await PressAsync(c, c.Page.GetByTestId("viewer-close"));
            return;
        }

        var scrollBefore = await ScrollYAsync(c);
        await PressAsync(c, c.Page.GetByTestId("viewer-close"));
        var back = await WaitUntilAsync(async () => !await ViewerIsOpenAsync(c) && await CellPlaceAsync(c, order[offscreen].Id) == "on");
        c.Check(back, $"closing on a photo of another month (item {offscreen + 1}) that was off the screen: the grid scrolled so that its cell is on the screen (from {scrollBefore:0} to {await ScrollYAsync(c):0} px)");
        c.Check(await WaitUntilAsync(async () => await FocusedAssetAsync(c) == order[offscreen].Id), "that cell has the keyboard focus");
        await c.Run.ScreenshotAsync(c.Page, $"5-closed-elsewhere-{c.Size.Name}.png");
    }

    // ---- 6. The page behind does not scroll ----
    private static async Task NoScrollStepAsync(Ctx c, List<Item> order)
    {
        await ReloadGridAsync(c);
        var y = await ScrollGridAsync(c, 250);
        var id = await FindVisibleCellAsync(c, order.Select(item => item.Id));
        if (id is null)
        {
            c.Check(false, "a cell is on the screen to open");
            return;
        }

        await OpenAsync(c, id);
        await c.Page.Mouse.MoveAsync(c.Size.Width / 2f, c.Size.Height / 2f);
        await c.Page.Mouse.WheelAsync(0, 700);
        await c.Page.Mouse.WheelAsync(0, -300);
        foreach (var key in new[] { "PageDown", "ArrowDown", "Space", "End" })
        {
            await c.Page.Keyboard.PressAsync(key);
        }

        if (c.Phone)
        {
            await SwipeAsync(c, c.Size.Width / 2.0, c.Size.Height * 0.8, c.Size.Width / 2.0, c.Size.Height * 0.3);
        }

        await c.Page.WaitForTimeoutAsync(500);
        c.Check(await ScrollYAsync(c) == y, $"the page behind does not scroll (wheel, keys{(c.Phone ? ", finger" : "")}): {await ScrollYAsync(c):0} px, was {y:0} px");
        c.Check(await ShownIdAsync(c) == id, "scrolling does not change the shown item");
    }

    // ----- Moving, opening, closing -----

    // Goes to the next or the previous item, and waits for the expected item. byGesture: a swipe (phone) or the arrow key (desktop);
    // otherwise the button (desktop) or the arrow key (phone: there are no buttons on a touch screen, task 3.3e).
    private static async Task<bool> MoveAsync(Ctx c, bool forward, bool byGesture, string expectedId)
    {
        if (c.Phone && byGesture)
        {
            var from = forward ? c.Size.Width * 0.8 : c.Size.Width * 0.2;
            var to = forward ? c.Size.Width * 0.2 : c.Size.Width * 0.8;
            await SwipeAsync(c, from, c.Size.Height * 0.65, to, c.Size.Height * 0.65);
        }
        else if (byGesture || c.Phone)
        {
            await c.Page.Keyboard.PressAsync(forward ? "ArrowRight" : "ArrowLeft");
        }
        else
        {
            await PressAsync(c, c.Page.GetByTestId(forward ? "viewer-next" : "viewer-previous"));
        }

        return await WaitUntilAsync(async () => await ShownIdAsync(c) == expectedId, seconds: 10);
    }

    // The walk uses a real swipe on the phone for every fifth step (and after a video, which keeps the arrow keys for itself), the Right /
    // Left key for the others (a swipe slides for a quarter of a second: all of them would take too long). On the desktop: the key every
    // second step, the button on the others.
    private static bool UsesGesture(Ctx c, int step, Item previous) =>
        c.Phone ? step % 5 == 0 || previous.IsVideo : step % 2 == 0 && !previous.IsVideo;

    // Opens a photo with a click (desktop) or a tap (phone) on its cell, and waits until the keys work.
    private static async Task OpenAsync(Ctx c, string id)
    {
        await PressAsync(c, c.Page.Locator($"[data-testid=timeline] [data-asset='{id}']"));
        await c.Page.GetByTestId("viewer").WaitForAsync(new LocatorWaitForOptions { Timeout = 15_000 });
        await TimelineCheck.WaitUntilAsync(c.Page,
            "() => { const v = document.querySelector('[data-testid=viewer]'); return !!v && v.contains(document.activeElement); }", timeoutSeconds: 10);
        await WaitUntilAsync(async () => await ShownIdAsync(c) == id);
    }

    private static Task PressAsync(Ctx c, ILocator locator) => c.Phone ? locator.TapAsync() : locator.ClickAsync();

    // A real finger movement (Chrome DevTools touch events), so pointer events happen like on a phone. It takes about a third of a
    // second: sent all at once, or lifted while still moving, Chrome sees a fling and swallows the next tap (found while writing this check).
    private static async Task SwipeAsync(Ctx c, double fromX, double fromY, double toX, double toY)
    {
        await TouchAsync(c, "touchStart", fromX, fromY);
        const int steps = 8;
        for (var i = 1; i <= steps; i++)
        {
            await Task.Delay(30);
            await TouchAsync(c, "touchMove", fromX + ((toX - fromX) * i / steps), fromY + ((toY - fromY) * i / steps));
        }

        await Task.Delay(120); // the finger rests before it lifts: no fling, so the next tap is not suppressed
        await TouchAsync(c, "touchEnd", null, null);
        await Task.Delay(200);
    }

    private static Task TouchAsync(Ctx c, string type, double? x, double? y) =>
        c.Cdp!.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
        {
            ["type"] = type,
            ["touchPoints"] = x is null ? Array.Empty<object>() : [new { x = x.Value, y = y!.Value }],
        });

    // ----- Reading the page -----

    private static async Task ReloadGridAsync(Ctx c)
    {
        try
        {
            await c.Page.GotoAsync(c.Run.Url("/"));
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("ERR_ABORTED", StringComparison.Ordinal))
        {
            // The step before closed the viewer with history.back(): that navigation was still settling. Once more.
            await Task.Delay(800);
            await c.Page.GotoAsync(c.Run.Url("/"));
        }

        await c.Page.Locator("[data-testid=timeline] [data-asset]").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30_000 });
        await TimelineCheck.WaitUntilAsync(c.Page, TimelineCheck.VisibleImagesAllLoadedScript, timeoutSeconds: 30);
    }

    // Scrolls to this place (or as far as the page goes) and returns where it ended.
    private static async Task<double> ScrollGridAsync(Ctx c, double y)
    {
        await c.Page.EvaluateAsync($"() => window.scrollTo(0, {y})");
        double last;
        do
        {
            last = await ScrollYAsync(c);
            await c.Page.WaitForTimeoutAsync(300);
        }
        while (await ScrollYAsync(c) != last);

        return last;
    }

    private static Task<double> ScrollYAsync(Ctx c) => c.Page.EvaluateAsync<double>("() => window.scrollY");

    private static async Task<bool> ViewerIsOpenAsync(Ctx c) => await c.Page.GetByTestId("viewer").CountAsync() > 0;

    private static async Task<string?> ShownIdAsync(Ctx c)
    {
        var stage = c.Page.GetByTestId("viewer-stage");
        return await stage.CountAsync() == 0 ? null : await stage.GetAttributeAsync("data-asset");
    }

    // "7" = the 7th item of the library in grid order (for a failure note); "none" when nothing is shown.
    private static async Task<string> PositionAsync(Ctx c, List<Item> order)
    {
        var shown = await ShownIdAsync(c);
        var index = order.FindIndex(item => item.Id == shown);
        return index < 0 ? "none" : (index + 1).ToString();
    }

    private static Task<string?> FocusedAssetAsync(Ctx c) =>
        c.Page.EvaluateAsync<string?>("() => document.activeElement?.getAttribute('data-asset') ?? null");

    private static Task<string> HashAsync(Ctx c) => c.Page.EvaluateAsync<string>("() => location.hash");

    // "on" = the cell is completely on the screen, "off" = it is not, "missing" = no such cell.
    private static Task<string> CellPlaceAsync(Ctx c, string id) =>
        c.Page.EvaluateAsync<string>(
            "(id) => { const cell = document.querySelector(`[data-testid=timeline] [data-asset='${id}']`); if (!cell) return 'missing'; const r = cell.getBoundingClientRect(); return r.top >= 0 && r.bottom <= innerHeight ? 'on' : 'off'; }",
            id);

    // The first cell of these items that is completely on the screen (below the top bar).
    private static Task<string?> FindVisibleCellAsync(Ctx c, IEnumerable<string> ids) =>
        c.Page.EvaluateAsync<string?>(
            "(ids) => { const ok = new Set(ids); for (const cell of document.querySelectorAll('[data-testid=timeline] [data-asset]')) { const r = cell.getBoundingClientRect(); if (ok.has(cell.dataset.asset) && r.top >= 70 && r.bottom <= innerHeight - 10 && r.left >= 0 && r.right <= innerWidth) return cell.dataset.asset; } return null; }",
            ids.ToArray());

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, int seconds = 5)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(100);
        }

        return await condition();
    }

    // The path of a link, without server and query (a signed link has a different query each time).
    private static string PathOf(string url) => new Uri(new Uri("http://server.invalid"), url).AbsolutePath;
}
