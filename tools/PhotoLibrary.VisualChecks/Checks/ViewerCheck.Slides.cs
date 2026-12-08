using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.3e, steps of check 2.5: no arrow buttons on a touch screen (they stay on a computer), and the swipe that follows the finger:
/// the picture is dragged with the finger, slides on to the neighbour, springs back after a short slow swipe, only stretches at the
/// first and last item, does not move for a move up or down or a second finger, works on a video, and stands still with
/// "prefers-reduced-motion". The finger is a real touch (Chrome DevTools touch events); on the desktop only the mouse is tried.
/// </summary>
public sealed partial class ViewerCheck
{
    // ----- The arrow buttons -----

    // On a touch screen the arrows are hidden (display: none); with a mouse they are shown. The keyboard arrows are checked by the walk.
    private static async Task ArrowsStateAsync(Ctx c, string where)
    {
        var next = await c.Page.EvaluateAsync<string>("() => { const b = document.querySelector('[data-testid=viewer-next]'); return b ? getComputedStyle(b).display : 'missing'; }");
        var visible = await c.Page.GetByTestId("viewer-next").IsVisibleAsync();
        if (c.Phone)
        {
            c.Check(next == "none" && !visible, $"on a touch screen the Next arrow is hidden ({where}; display: {next})");
            c.Check(await c.Page.GetByTestId("viewer-close").IsVisibleAsync() && await c.Page.GetByTestId("viewer-download").IsVisibleAsync(),
                $"on a touch screen the Close and Download buttons are still there ({where})");
        }
        else
        {
            c.Check(next != "none" && next != "missing" && visible, $"on a computer the Next arrow is shown ({where}; display: {next})");
            c.Check(await c.Page.GetByTestId("viewer-previous").CountAsync() == 0 || await c.Page.GetByTestId("viewer-previous").IsVisibleAsync(),
                $"on a computer the Previous arrow is shown when there is a previous item ({where})");
        }
    }

    // ----- Slides -----

    private static bool IsReadyPhoto(Item item) =>
        !item.IsVideo && item.Asset.ThumbStatus == "Ready" && item.Asset.Urls.Preview is not null && item.Asset.Urls.Small is not null;

    private static async Task SlidesStepAsync(Ctx c, List<Item> order)
    {
        // Four photos in a row (before, shown, next, one more) with the shown one at least second.
        var start = -1;
        for (var i = 1; i + 2 < order.Count && start < 0; i++)
        {
            if (Enumerable.Range(i - 1, 4).All(k => IsReadyPhoto(order[k])))
            {
                start = i;
            }
        }

        if (start < 0)
        {
            c.Run.Skip($"[{c.Size.Name}] slides: the dev library has no run of 4 photos with previews");
            return;
        }

        await ReloadGridAsync(c);
        await ScrollGridAsync(c, 0);
        await OpenAsync(c, order[0].Id);
        for (var k = 1; k <= start; k++)
        {
            if (!await MoveAsync(c, forward: true, byGesture: false, expectedId: order[k].Id))
            {
                c.Check(false, $"[slides] could not walk to item {k + 1}");
                return;
            }
        }

        // Neighbours are on the page and loaded BEFORE anybody swipes: they can never slide in empty.
        var before = order[start - 1];
        var shown = order[start];
        var after = order[start + 1];
        var ready = await TimelineCheck.WaitUntilAsync(c.Page,
            $"() => {{ const s = ({SlideProbe.SlidesScript.Trim()})(); return s.split('|').length === 3 && !s.includes(':false') && s.includes('-1:{before.Id}') && s.includes('1:{after.Id}'); }}", timeoutSeconds: 20);
        var slidesText = await c.Page.EvaluateAsync<string>(SlideProbe.SlidesScript);
        c.Check(ready, $"the item before, the shown item and the item after are all on the page with their pictures loaded ({slidesText})");
        c.Check(await c.Page.GetByTestId("viewer-neighbour-stage").CountAsync() == 2 && await c.Page.GetByTestId("viewer-stage").CountAsync() == 1,
            "only the shown item has the test id viewer-stage (its two neighbours have their own)");
        await ArrowsStateAsync(c, "a middle item");

        if (!c.Phone)
        {
            await MouseDoesNotDragAsync(c, shown);
            await c.Page.EvaluateAsync("() => document.querySelector('[data-testid=viewer-close]').click()");
            return;
        }

        var width = c.Size.Width;
        var y = c.Size.Height * 0.65;

        // A. The picture follows the finger: the shown slide moves with it, its neighbours come in beside it.
        await FingerDownAsync(c, width * 0.8, y);
        await FingerMoveAsync(c, width * 0.8, width * 0.5, y, steps: 8, stepMs: 20);
        await Task.Delay(150);
        var offset = width * -0.3;
        var shownLeft = await LeftOfAsync(c, shown);
        var afterLeft = await LeftOfAsync(c, after);
        var beforeLeft = await LeftOfAsync(c, before);
        c.Check(shownLeft is { } s && Math.Abs(s - offset) <= 6, $"while the finger is down, the shown picture follows it ({shownLeft:0.#} px, the finger moved {offset:0.#} px)");
        c.Check(afterLeft is { } a && Math.Abs(a - (width + offset)) <= 6, $"the next picture comes in beside it, loaded ({afterLeft:0.#} px)");
        c.Check(beforeLeft is { } b && Math.Abs(b - (-width + offset)) <= 6, $"the previous picture waits on the other side ({beforeLeft:0.#} px)");
        var held = SlideProbe.ParseSlides(await c.Page.EvaluateAsync<string>(SlideProbe.SlidesScript));
        c.Check(held.All(slide => slide.Loaded), "no slide is empty while it slides in");
        c.Check(await ShownIdAsync(c) == shown.Id, "the item does not change while the finger is still down");
        await c.Run.ScreenshotAsync(c.Page, $"7-dragging-{c.Size.Name}.png");

        // B. Lifted after a third of the width: the picture slides on to the next item, in several frames.
        var lefts = await ReleaseAndSampleAsync(c, after.Asset.Id);
        var motion = SlideProbe.Analyse(lefts);
        c.Check(motion.IsAnimatedToRest(), $"after a long swipe the next picture slides in smoothly (from {motion.Start:0} px, {motion.Between} frames in between, ends at {motion.End:0.#} px)");
        c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == after.Id), "after the slide the next item is shown");
        c.Check(await LeftOfAsync(c, after) is { } rest && Math.Abs(rest) <= 1, "and it lies exactly at the rest place");

        // C. A short, slow swipe springs back.
        await FingerDownAsync(c, width * 0.6, y);
        await FingerMoveAsync(c, width * 0.6, width * 0.6 - 60, y, steps: 6, stepMs: 70);
        await Task.Delay(250);
        var heldLeft = await LeftOfAsync(c, after);
        c.Check(heldLeft is { } h && Math.Abs(h - -60) <= 6, $"a short move drags the picture too ({heldLeft:0.#} px)");
        lefts = await ReleaseAndSampleAsync(c, after.Asset.Id, 700);
        motion = SlideProbe.Analyse(lefts);
        c.Check(motion.IsAnimatedToRest(), $"after a short slow swipe the picture springs back smoothly ({motion.Between} frames in between, ends at {motion.End:0.#} px)");
        await Task.Delay(300);
        c.Check(await ShownIdAsync(c) == after.Id, "a short slow swipe does not change the item");

        // D. A short but quick flick goes on.
        var next = order[start + 2];
        await FingerDownAsync(c, width * 0.7, y);
        await FingerMoveAsync(c, width * 0.7, width * 0.7 - 75, y, steps: 3, stepMs: 25);
        await FingerUpAsync(c);
        c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == next.Id, seconds: 5), "a short, quick flick (75 px in 75 ms) goes to the next item");
        await c.Run.ScreenshotAsync(c.Page, $"7-flicked-{c.Size.Name}.png");

        await VerticalAndSecondFingerAsync(c, order[start + 2]);
        await EdgesAsync(c, order);
        await VideoSlidesAsync(c, order);
        await ReducedMotionAsync(c, order, start);
    }

    // The mouse does not drag the picture (a mouse has the arrow buttons and keys).
    private static async Task MouseDoesNotDragAsync(Ctx c, Item shown)
    {
        await c.Page.Mouse.MoveAsync(c.Size.Width * 0.8f, c.Size.Height * 0.65f);
        await c.Page.Mouse.DownAsync();
        await c.Page.Mouse.MoveAsync(c.Size.Width * 0.4f, c.Size.Height * 0.65f, new MouseMoveOptions { Steps = 8 });
        var left = await LeftOfAsync(c, shown);
        await c.Page.Mouse.UpAsync();
        await c.Page.WaitForTimeoutAsync(600);
        c.Check(left is { } l && Math.Abs(l) <= 1 && await ShownIdAsync(c) == shown.Id, "a mouse drag does not move the picture or change the item");
    }

    // A move up or down, and a second finger, do not drag the picture sideways.
    private static async Task VerticalAndSecondFingerAsync(Ctx c, Item shown)
    {
        var width = c.Size.Width;
        var scrollY = await ScrollYAsync(c);

        await FingerDownAsync(c, width * 0.5, c.Size.Height * 0.8);
        await FingerMoveAsync(c, width * 0.5, width * 0.55, c.Size.Height * 0.8, c.Size.Height * 0.3, steps: 8, stepMs: 20);
        var verticalLeft = await LeftOfAsync(c, shown);
        await FingerUpAsync(c);
        await Task.Delay(500);
        c.Check(verticalLeft is { } v && Math.Abs(v) <= 1 && await ShownIdAsync(c) == shown.Id && await ScrollYAsync(c) == scrollY,
            $"a move up (a little sideways) does not drag the picture sideways, does not scroll the page behind and does not change the item ({verticalLeft:0.#} px)");

        // A second finger (a pinch) while the first drags: the picture goes back to its place.
        var y = c.Size.Height * 0.65;
        await FingerDownAsync(c, width * 0.7, y);
        await FingerMoveAsync(c, width * 0.7, width * 0.55, y, steps: 5, stepMs: 20);
        var dragged = await LeftOfAsync(c, shown);
        await TouchPointsAsync(c, "touchStart", (width * 0.55, y), (width * 0.3, y));
        var backAtRest = await WaitUntilAsync(async () => await LeftOfAsync(c, shown) is { } l && Math.Abs(l) <= 1, seconds: 3);
        await TouchPointsAsync(c, "touchMove", (width * 0.5, y), (width * 0.2, y));
        await TouchPointsAsync(c, "touchMove", (width * 0.45, y), (width * 0.1, y));
        await Task.Delay(100);
        var whilePinching = await LeftOfAsync(c, shown);
        await TouchAsync(c, "touchEnd", null, null);
        await Task.Delay(500);
        c.Check(dragged is { } d && Math.Abs(d) > 20, $"(the first finger dragged the picture first: {dragged:0.#} px)");
        c.Check(backAtRest && whilePinching is { } w && Math.Abs(w) <= 1 && await ShownIdAsync(c) == shown.Id,
            $"a second finger (pinch) sends the picture back to its place and does not change the item ({whilePinching:0.#} px)");
        c.Check(await ScrollYAsync(c) == scrollY, "and the page behind did not scroll");
    }

    // At the first and the last item the picture only stretches a little and springs back.
    private static async Task EdgesAsync(Ctx c, List<Item> order)
    {
        var width = c.Size.Width;
        var y = c.Size.Height * 0.65;

        async Task CheckEdgeAsync(Item item, bool towardsNothingIsRight, string what)
        {
            // The finger moves towards the side where there is no item: to the right at the first item, to the left at the last one.
            var from = towardsNothingIsRight ? width * 0.2 : width * 0.8;
            var to = towardsNothingIsRight ? width * 0.6 : width * 0.4;
            await FingerDownAsync(c, from, y);
            await FingerMoveAsync(c, from, to, y, steps: 8, stepMs: 20);
            await Task.Delay(150);
            var left = await LeftOfAsync(c, item);
            var fingerMoved = Math.Abs(to - from);
            var slides = SlideProbe.ParseSlides(await c.Page.EvaluateAsync<string>(SlideProbe.SlidesScript));
            var missingSlot = towardsNothingIsRight ? -1 : 1;
            c.Check(left is { } l && Math.Sign(l) == (towardsNothingIsRight ? 1 : -1) && Math.Abs(l) > 15 && Math.Abs(l) < fingerMoved * 0.75,
                $"{what}: the picture stretches a little ({left:0.#} px) but less than the finger ({fingerMoved:0.#} px)");
            c.Check(slides.All(slide => slide.Slot != missingSlot), $"{what}: there is no picture on that side to slide in");
            await c.Run.ScreenshotAsync(c.Page, $"7-edge-{(towardsNothingIsRight ? "first" : "last")}-{c.Size.Name}.png");
            var motion = SlideProbe.Analyse(await ReleaseAndSampleAsync(c, item.Asset.Id, 700));
            c.Check(motion.IsAnimatedToRest(), $"{what}: after the finger lifts it springs back smoothly ({motion.Between} frames in between)");
            await Task.Delay(300);
            c.Check(await ShownIdAsync(c) == item.Id, $"{what}: the item did not change");

            // A quick flick towards the missing side changes nothing either.
            await FingerDownAsync(c, from, y);
            await FingerMoveAsync(c, from, from + ((to - from) / Math.Abs(to - from) * 90), y, steps: 3, stepMs: 25);
            await FingerUpAsync(c);
            await Task.Delay(800);
            c.Check(await ShownIdAsync(c) == item.Id && await LeftOfAsync(c, item) is { } rest && Math.Abs(rest) <= 1, $"{what}: a quick flick past the end does nothing");
        }

        // The newest item.
        await CloseViewerAsync(c);
        await ReloadGridAsync(c);
        await ScrollGridAsync(c, 0);
        await OpenAsync(c, order[0].Id);
        await CheckEdgeAsync(order[0], towardsNothingIsRight: true, "first item");
        await CloseViewerAsync(c);

        // The oldest item (its month is scrolled to; the cell is there when its month is loaded).
        var last = order[^1];
        await ReloadGridAsync(c);
        await c.Page.Locator($"[data-month='{last.Month}']").ScrollIntoViewIfNeededAsync();
        var cell = c.Page.Locator($"[data-testid=timeline] [data-asset='{last.Id}']");
        if (!await TimelineCheck.WaitUntilCountAsync(cell, 1, timeoutSeconds: 30))
        {
            c.Run.Skip($"[{c.Size.Name}] last item: its cell is not loaded (a very long last month)");
            return;
        }

        await OpenAsync(c, last.Id);
        await CheckEdgeAsync(last, towardsNothingIsRight: false, "last item");
        await CloseViewerAsync(c);
    }

    // A video: the neighbour of a video is only its poster, the video plays while the picture is dragged, and it still seeks afterwards.
    private static async Task VideoSlidesAsync(Ctx c, List<Item> order)
    {
        var video = order.FirstOrDefault(item => item.IsVideo);
        if (video is null)
        {
            c.Run.Skip($"[{c.Size.Name}] video slides: the dev library has no video");
            return;
        }

        var index = order.IndexOf(video);
        var neighbourIndex = index > 0 && IsReadyPhoto(order[index - 1]) ? index - 1 : index + 1 < order.Count && IsReadyPhoto(order[index + 1]) ? index + 1 : -1;
        if (neighbourIndex < 0)
        {
            c.Run.Skip($"[{c.Size.Name}] video slides: the first video has no photo next to it");
            return;
        }

        var neighbour = order[neighbourIndex];
        var videoIsNext = index > neighbourIndex; // from the photo, the video is the next (older) item
        var width = c.Size.Width;
        var y = c.Size.Height * 0.45; // the picture, not the bottom 64 px (the control bar)

        await ReloadGridAsync(c);
        await c.Page.Locator($"[data-month='{neighbour.Month}']").ScrollIntoViewIfNeededAsync();
        var cell = c.Page.Locator($"[data-testid=timeline] [data-asset='{neighbour.Id}']");
        c.Check(await TimelineCheck.WaitUntilCountAsync(cell, 1, timeoutSeconds: 30), "the photo next to a video is in the grid");
        await OpenAsync(c, neighbour.Id);
        var slideReady = await WaitUntilAsync(async () =>
            SlideProbe.ParseSlides(await c.Page.EvaluateAsync<string>(SlideProbe.SlidesScript)).Any(slide => slide.Id == video.Id && slide.Loaded), seconds: 20);
        c.Check(slideReady, "the video next to the shown photo is a slide with its poster");
        c.Check(await c.Page.Locator("video").CountAsync() == 0, "a neighbour video is only a picture: no video player (no big file) is on the page");

        // Swipe onto the video.
        await SwipeAsync(c, width * (videoIsNext ? 0.8 : 0.2), y, width * (videoIsNext ? 0.2 : 0.8), y);
        c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == video.Id, seconds: 10), "a swipe slides onto the video");
        c.Check(await WaitVideoReadyAsync(c), "the video loads its length after the slide");

        // It plays while the picture is dragged.
        await c.Page.EvaluateAsync($"async () => {{ const v = {VideoElementScript}; v.muted = true; v.loop = true; await v.play(); }}");
        c.Check(await TimelineCheck.WaitUntilAsync(c.Page, $"() => {VideoElementScript}.currentTime > 0.3", timeoutSeconds: 20), "the video plays");
        await FingerDownAsync(c, width * 0.75, y);
        await FingerMoveAsync(c, width * 0.75, width * 0.55, y, steps: 6, stepMs: 25);
        await Task.Delay(200);
        var left = await LeftOfAsync(c, video);
        var stillPlaying = await c.Page.EvaluateAsync<bool>($"() => !{VideoElementScript}.paused");
        c.Check(left is { } l && Math.Abs(l - (-width * 0.2)) <= 6, $"a playing video's picture follows the finger ({left:0.#} px)");
        c.Check(stillPlaying, "the video keeps playing while it is dragged");
        await c.Run.ScreenshotAsync(c.Page, $"7-video-dragging-{c.Size.Name}.png");
        var motion = SlideProbe.Analyse(await ReleaseAndSampleAsync(c, video.Asset.Id, 700));
        c.Check(motion.IsAnimatedToRest(), $"a short drag on a playing video springs back ({motion.Between} frames in between)");
        await Task.Delay(300);
        c.Check(await ShownIdAsync(c) == video.Id && await c.Page.EvaluateAsync<bool>($"() => !{VideoElementScript}.paused"), "the video is still shown and playing");

        // It still seeks.
        var duration = await c.Page.EvaluateAsync<double>($"() => {VideoElementScript}.duration");
        var reached = await c.Page.EvaluateAsync<double>(
            $"() => new Promise(done => {{ const v = {VideoElementScript}; v.addEventListener('seeked', () => done(v.currentTime), {{ once: true }}); v.currentTime = v.duration / 2; }})");
        c.Check(Math.Abs(reached - (duration / 2)) <= 1.5, $"the video still jumps ({reached:0.0} s of {duration:0.0} s)");

        // A finger that goes down on the control bar belongs to the video: the picture does not move.
        var bottom = await c.Page.EvaluateAsync<double>($"() => {VideoElementScript}.getBoundingClientRect().bottom");
        await FingerDownAsync(c, width * 0.7, bottom - 30);
        await FingerMoveAsync(c, width * 0.7, width * 0.4, bottom - 30, steps: 6, stepMs: 25);
        var barLeft = await LeftOfAsync(c, video);
        await FingerUpAsync(c);
        await Task.Delay(400);
        c.Check(barLeft is { } bl && Math.Abs(bl) <= 1 && await ShownIdAsync(c) == video.Id, "a finger on the video's control bar does not drag the picture");
        await c.Page.EvaluateAsync($"() => {VideoElementScript}.pause()");
        await CloseViewerAsync(c);
    }

    // "prefers-reduced-motion": the picture does not follow the finger and nothing slides, but a swipe still changes the item.
    private static async Task ReducedMotionAsync(Ctx c, List<Item> order, int start)
    {
        var width = c.Size.Width;
        var y = c.Size.Height * 0.65;
        var shown = order[start];
        var after = order[start + 1];

        await c.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.Reduce });
        try
        {
            await ReloadGridAsync(c);
            await ScrollGridAsync(c, 0);
            await OpenAsync(c, order[0].Id);
            for (var k = 1; k <= start; k++)
            {
                await MoveAsync(c, forward: true, byGesture: false, expectedId: order[k].Id);
            }

            await FingerDownAsync(c, width * 0.8, y);
            await FingerMoveAsync(c, width * 0.8, width * 0.5, y, steps: 8, stepMs: 20);
            await Task.Delay(150);
            var left = await LeftOfAsync(c, shown);
            c.Check(left is { } l && Math.Abs(l) <= 1, $"reduced motion: the picture does not follow the finger ({left:0.#} px)");

            var lefts = await ReleaseAndSampleAsync(c, after.Asset.Id, 700);
            c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == after.Id, seconds: 5), "reduced motion: a swipe still changes the item");
            var motion = SlideProbe.Analyse(lefts);
            c.Check(motion.Between == 0 && Math.Abs(motion.End) <= 1, $"reduced motion: nothing slides ({motion.Between} frames in between)");
            await CloseViewerAsync(c);
        }
        finally
        {
            await c.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.NoPreference });
        }
    }

    // ----- Fingers -----

    private static Task FingerDownAsync(Ctx c, double x, double y) => TouchAsync(c, "touchStart", x, y);

    private static Task FingerUpAsync(Ctx c) => TouchAsync(c, "touchEnd", null, null);

    // The finger moves in a straight line along the same height, in equal steps.
    private static Task FingerMoveAsync(Ctx c, double fromX, double toX, double y, int steps, int stepMs) =>
        FingerMoveAsync(c, fromX, toX, y, y, steps, stepMs);

    private static async Task FingerMoveAsync(Ctx c, double fromX, double toX, double fromY, double toY, int steps, int stepMs)
    {
        for (var i = 1; i <= steps; i++)
        {
            await Task.Delay(stepMs);
            await TouchAsync(c, "touchMove", fromX + ((toX - fromX) * i / steps), fromY + ((toY - fromY) * i / steps));
        }
    }

    // Several fingers at once (every finger that is down must be listed).
    private static Task TouchPointsAsync(Ctx c, string type, params (double X, double Y)[] points) =>
        c.Cdp!.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
        {
            ["type"] = type,
            ["touchPoints"] = points.Select((point, id) => new { x = point.X, y = point.Y, id }).ToArray(),
        });

    // Starts writing down where a slide is in every frame, lifts the finger, and gives the list.
    private static async Task<double[]> ReleaseAndSampleAsync(Ctx c, Guid assetId, int milliseconds = 800)
    {
        var sampling = c.Page.EvaluateAsync<double[]>(SlideProbe.SampleScript(assetId, milliseconds));
        await Task.Delay(80); // a few frames at the held place first
        await FingerUpAsync(c);
        return await sampling;
    }

    private static Task<double?> LeftOfAsync(Ctx c, Item item) => c.Page.EvaluateAsync<double?>(SlideProbe.LeftScript(item.Asset.Id));

    private static async Task CloseViewerAsync(Ctx c)
    {
        if (await ViewerIsOpenAsync(c))
        {
            // A hidden bar cannot be clicked (it is inert, task 3.3f-1): Esc closes the viewer then.
            if (await c.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=viewer]').dataset.controlsHidden === 'true'"))
            {
                await c.Page.Keyboard.PressAsync("Escape");
            }
            else
            {
                await PressAsync(c, c.Page.GetByTestId("viewer-close"));
            }

            await WaitUntilAsync(async () => !await ViewerIsOpenAsync(c));
        }
    }
}
