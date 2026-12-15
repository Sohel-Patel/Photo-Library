using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.3f-2, step A6l of check 3.3 on the real phone: zoom. A REAL double tap (<c>adb shell input tap</c> twice) zooms in around the
/// point, the sharper original loads on top of the preview (asked for once; the check takes two real screenshots and the one with the
/// original must be sharper), one real finger pans (<c>input swipe</c>) and does not swipe to the next item, a real double tap zooms out,
/// two fingers pinch out and in (Plan A on Android 14 and newer: two REAL fingers from Android's <c>uinput</c> tool, see
/// <see cref="PhoneTouch"/>; Plan B on older Android: two touch points through the WebView's debug link; the page is read while the
/// fingers stay on the screen), a pinch past the smallest size springs back to normal size, the swipe works again at normal size, and the real
/// Back key closes the viewer while it is zoomed. The dev library is only read.
/// Not done on the phone (done by check 2.5): a broken original, a HEIC photo, a video, a window resize, "prefers-reduced-motion",
/// and the "Loading..." text (it needs a slow server).
/// </summary>
public sealed partial class PhonePhotosCheck
{
    private static async Task<ViewerCheck.ZoomState?> ZoomOfAsync(PhoneDriver d) =>
        ViewerCheck.ParseZoom(await d.Page.EvaluateAsync<JsonElement>(ViewerCheck.ZoomScript));

    // Waits until the zoom stops changing (the animation is over) and gives it.
    private static async Task<ViewerCheck.ZoomState?> ZoomStillAsync(PhoneDriver d, int seconds = 6)
    {
        ViewerCheck.ZoomState? last = null;
        var stopAt = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < stopAt)
        {
            await Task.Delay(150, d.Token);
            var now = await ZoomOfAsync(d);
            if (now is not null && last is not null && Math.Abs(now.Scale - last.Scale) < 0.001 && Math.Abs(now.Tx - last.Tx) < 0.1 && Math.Abs(now.Ty - last.Ty) < 0.1)
            {
                return now;
            }

            last = now;
        }

        return last;
    }

    // How many times the page asked for this file (the browser's own list of requests; the original has its own address).
    private static Task<int> RequestsOfAsync(PhoneDriver d, string url)
    {
        var key = url.Contains("/api/", StringComparison.Ordinal) ? url[url.IndexOf("/api/", StringComparison.Ordinal)..] : url;
        return d.Page.EvaluateAsync<int>("(k) => performance.getEntriesByType('resource').filter(e => e.name.includes(k)).length", key.Split('?')[0]);
    }

    private static async Task<bool> WaitSharpAsync(PhoneDriver d, int seconds)
    {
        var stopAt = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < stopAt)
        {
            if ((await ZoomOfAsync(d))?.Sharp is { Loaded: true, Width: > 0 })
            {
                return true;
            }

            await Task.Delay(120, d.Token);
        }

        return false;
    }

    private static async Task ViewerZoomAsync(World w, LibraryItem firstJuly)
    {
        var run = w.Run;
        var d = w.Driver;
        var flat = w.Library.Flat;

        // A JPEG with a preview, not bigger than 25 MP (so it can have a sharper original), with a ready photo after it (for the swipe at the end).
        var shown = flat.Skip(Math.Max(0, firstJuly.FlatIndex)).Concat(flat).FirstOrDefault(item => IsReadyPhoto(item) && item.FlatIndex + 1 < flat.Count && IsReadyPhoto(flat[item.FlatIndex + 1])
            && item.Asset.MimeType == "image/jpeg" && item.Asset.Width is > 0 && item.Asset.Height is > 0
            && (long)item.Asset.Width.Value * item.Asset.Height.Value <= 25_000_000 && item.Asset.Height > item.Asset.Width);
        if (shown is null)
        {
            run.Skip("A6l. The dev library has no portrait JPEG with a ready photo after it: the zoom steps are skipped");
            return;
        }

        var after = flat[shown.FlatIndex + 1];
        var size = await d.Page.EvaluateAsync<double[]>("() => [innerWidth, innerHeight]");
        var spot = (X: size[0] * 0.5, Y: size[1] * 0.5);
        var display = await d.App.DisplaySizeAsync(d.Token);
        var originalUrl = shown.Asset.Urls.Original!;
        var samples = new List<ZoomSample>(); // the time of the sharp original, 3 zooms on 3 photos (ZoomTimeRule)

        try
        {
            // The step before may have left a viewer open with its bar hidden (the Close button is inert then): the real Back key closes it.
            if (await d.ExistsAsync("viewer"))
            {
                await d.BackAsync();
                await d.WaitConditionAsync("document.querySelector('[data-testid=viewer]') === null", TimeSpan.FromSeconds(8));
            }

            var memoryBefore = await d.App.MemoryKbAsync(d.Token);
            Assert(await OpenItemAsync(d, shown.Asset), "A6l. The viewer opens on a portrait JPEG");
            await d.WaitConditionAsync("(() => { const i = document.querySelector('[data-testid=viewer-preview]'); return !!i && i.complete && i.naturalWidth > 0; })()", TimeSpan.FromSeconds(30));
            var rest = await ZoomStillAsync(d);
            run.Check(rest is { HasLayer: true, Scale: 1, Sharp: { HasSrc: false } } && !rest.IsZoomed, "A6l. At normal size the picture has a zoom layer, scale 1, and has not asked for the original");
            if (rest?.Rest is null)
            {
                run.Check(false, "A6l. The page did not say where the picture is");
                return;
            }

            // The browser keeps only the last 250 requests (the grid's thumbnails filled the list): empty it and make it bigger, then count.
            await d.Page.EvaluateAsync("() => { performance.clearResourceTimings(); performance.setResourceTimingBufferSize(5000); }");
            run.Check(await RequestsOfAsync(d, originalUrl) == 0, "A6l. No request for the original yet");
            await d.ShotAsync("A6l-1-normal");

            // The page writes down what happens to the viewer (resizes, touches that start or end, the shown item, the zoom flag): printed only
            // when the pan step fails, to say WHY (found on the Oppo: the zoom was gone before the finger touched the screen).
            await d.Page.EvaluateAsync("""
                () => {
                    window.__resizes = [];
                    window.__zoomLog = [];
                    const t0 = performance.now();
                    const root = document.querySelector('[data-testid=viewer]');
                    const log = text => window.__zoomLog.push(`${Math.round(performance.now() - t0)}ms ${text}`);
                    window.__zoomMark = text => log(`-- ${text}`);
                    window.addEventListener('resize', () => { window.__resizes.push(`${innerWidth}x${innerHeight}`); log(`resize ${innerWidth}x${innerHeight}`); });
                    for (const type of ['pointerdown', 'pointerup', 'pointercancel']) {
                        window.addEventListener(type, e => log(`${type} id=${e.pointerId} ${e.pointerType} x=${Math.round(e.clientX)} y=${Math.round(e.clientY)} zoomed=${root?.dataset.zoomed ?? 'no'}`), true);
                    }
                    document.addEventListener('visibilitychange', () => log(`visibility ${document.visibilityState}`));
                    new MutationObserver(() => log(`viewer: current=${root?.dataset.current?.slice(0, 8)} zoomed=${root?.dataset.zoomed ?? 'no'} transform=${root?.querySelector('.viewer-zoom')?.style.transform}`))
                        .observe(root, { attributes: true, attributeFilter: ['data-current', 'data-zoomed'] });
                }
                """);

            // A6l-1. A real double tap zooms in around the point.
            await d.Page.EvaluateAsync(TapTimingScript);
            await d.TwoTapsPointAsync(spot.X, spot.Y);
            var events = await TapEventsAsync(d);
            var downs = events.Where(e => e.Kind == "down").ToList();
            var ups = events.Where(e => e.Kind == "up").ToList();
            var gap = downs.Count == 2 && ups.Count == 2 ? downs[1].Time - ups[0].Time : double.NaN;
            var zoomed = await ZoomStillAsync(d);
            if (double.IsNaN(gap) || gap > 300)
            {
                // The two taps of adb were too slow for a double tap. Same rule as A6k: say so, and the rest of the step uses touch events through the debug link.
                run.Note($"A6l. adb's two taps were {gap:0} ms apart (too slow for a double tap); the real double tap is not checked, a double tap through the WebView's debug link is used instead");
                ups.Clear(); // the finger times of adb's slow taps do not belong to this double tap
                await DoubleTapByDebugLinkAsync(d, spot);
                zoomed = await ZoomStillAsync(d);
            }
            else
            {
                run.Check(zoomed is { IsZoomed: true }, $"A6l. A REAL double tap (gap {gap:0} ms) zooms in");
            }

            if (zoomed is not { IsZoomed: true })
            {
                run.Check(false, "A6l. The photo did not zoom in; the rest of the zoom steps are skipped");
                return;
            }

            var wantedScale = ViewerCheck.ExpectedDoubleTapScale(rest);
            run.Check(Math.Abs(zoomed.Scale - wantedScale) < 0.05, $"A6l. It zooms to the size that fills the screen: {zoomed.Scale:0.00}x (expected {wantedScale:0.00}x)");
            run.Check(zoomed.NoGaps, "A6l. The zoomed picture has no black gap beyond its edges");
            var centreBefore = (X: spot.X - rest.Stage!.Left, Y: spot.Y - rest.Stage.Top);
            var pointUnder = (X: (spot.X - zoomed.Stage!.Left - zoomed.Tx) / zoomed.Scale, Y: (spot.Y - zoomed.Stage.Top - zoomed.Ty) / zoomed.Scale);
            run.Check(Math.Abs(pointUnder.X - centreBefore.X) < 6 && Math.Abs(pointUnder.Y - centreBefore.Y) < 6,
                $"A6l. The point that was tapped stays under the finger (it moved {Math.Abs(pointUnder.X - centreBefore.X):0.0} / {Math.Abs(pointUnder.Y - centreBefore.Y):0.0} px)");
            await d.ShotAsync("A6l-2-zoomed");

            // A6l-2. The sharper original: asked for once, loaded, and a REAL screenshot with it is sharper than one without.
            var needed = ViewerCheck.ExpectedSharpNeeded(rest, zoomed.Scale);
            if (needed)
            {
                var loaded = await WaitSharpAsync(d, 40);
                // By the page's own clock (the finger lifting -> the picture shown): the time the check spends on adb and screenshots is not counted.
                var marks = await d.Page.EvaluateAsync<double[]>("() => { const s = document.querySelector('[data-testid=viewer-sharp]'); return [Number(s.dataset.asked), Number(s.dataset.loaded)]; }");
                var fromLift = ups.Count > 0 ? marks[1] - ups[^1].Time : double.NaN;
                var now = await ZoomStillAsync(d);
                run.Check(loaded, $"A6l. The original loads on top of the preview ({fromLift:0} ms after the finger lifted, over Wi-Fi)");
                if (double.IsNaN(fromLift))
                {
                    run.Note("A6l. The time from the finger lifting is not judged (the double tap was sent through the debug link)");
                }
                else if (await ReadZoomSampleAsync(d, shown, ups[^1].Time) is { } first)
                {
                    // Zoom 1 of 3: judged together with two more photos at the end of this step (ZoomTimeRule: the median, and no single zoom over 2 s).
                    samples.Add(first);
                    run.Note($"A6l. zoom 1 of {ZoomTimeRule.Samples}: {first.Describe()}");
                }
                run.Check(now?.Sharp is { Loaded: true } s && s.Width * s.Height > rest.PreviewW * rest.PreviewH * 1.5 && now.Failed == false,
                    $"A6l. The original is bigger than the preview ({now?.Sharp?.Width:0} x {now?.Sharp?.Height:0} against {rest.PreviewW:0} x {rest.PreviewH:0}) and nothing failed");
                run.Check(await RequestsOfAsync(d, originalUrl) == 1, $"A6l. The original was asked for exactly once ({await RequestsOfAsync(d, originalUrl)})");

                var crop = (Left: display.Width / 6, Top: (display.Height / 2) - 350, Width: display.Width * 2 / 3, Height: 700);
                await d.Page.EvaluateAsync("() => { const s = document.querySelector('[data-testid=viewer-sharp]'); s.style.transition = 'none'; }");
                var withOriginal = ImageSharpness.ScoreOfCrop(await d.Adb.ScreenshotAsync(d.Token), crop.Left, crop.Top, crop.Width, crop.Height);
                await d.Page.EvaluateAsync("() => document.querySelector('[data-testid=viewer-sharp]').style.visibility = 'hidden'");
                await Task.Delay(500, d.Token);
                var previewOnly = ImageSharpness.ScoreOfCrop(await d.Adb.ScreenshotAsync(d.Token), crop.Left, crop.Top, crop.Width, crop.Height);
                await d.Page.EvaluateAsync("() => { const s = document.querySelector('[data-testid=viewer-sharp]'); s.style.removeProperty('visibility'); s.style.removeProperty('transition'); }");
                run.Check(withOriginal > previewOnly * 1.15,
                    $"A6l. A real screenshot is sharper with the original than with the stretched preview (score {withOriginal:0.0} against {previewOnly:0.0})");
                await d.ShotAsync("A6l-3-sharp");

                var memoryAfter = await d.App.MemoryKbAsync(d.Token);
                if (memoryBefore is not null && memoryAfter is not null)
                {
                    run.Note($"A6l. The app's memory (dumpsys meminfo, total): {memoryBefore / 1024} MB before, {memoryAfter / 1024} MB zoomed with the original");
                    run.Check(memoryAfter - memoryBefore < 500 * 1024, $"A6l. Zooming did not take a huge amount of memory ({(memoryAfter - memoryBefore) / 1024} MB more)");
                }
            }
            else
            {
                run.Note($"A6l. At {zoomed.Scale:0.00}x the preview is still sharp enough on this phone, so no original is asked for");
                run.Check(await RequestsOfAsync(d, originalUrl) == 0, "A6l. The original was not asked for (the preview is enough)");
            }

            // A6l-3. One real finger pans and does not swipe to the next item.
            var panFrom = (X: size[0] * 0.7, Y: size[1] * 0.55);
            var panTo = (X: size[0] * 0.45, Y: size[1] * 0.45);
            await d.Page.EvaluateAsync("() => window.__zoomMark?.('before the pan swipe')");
            await d.SwipeAsync(panFrom.X, panFrom.Y, panTo.X, panTo.Y, 500);
            await Task.Delay(500, d.Token);
            var panned = await ZoomStillAsync(d);
            var moved = panned is not null && (panned.Tx < zoomed.Tx - 10 || panned.Ty < zoomed.Ty - 10);
            var stillSameItem = await ShownIdAsync(d) == shown.Asset.Id.ToString("D");
            var resizes = await d.Page.EvaluateAsync<string[]>("() => window.__resizes ?? []");
            run.Check(moved && stillSameItem && panned!.IsZoomed,
                $"A6l. One real finger pans the picture ({panned?.Tx - zoomed.Tx:0} / {panned?.Ty - zoomed.Ty:0} px) and does not change the item"
                + (moved && stillSameItem && panned!.IsZoomed ? "" : $" [same item: {stillSameItem}, still zoomed: {panned?.IsZoomed}, scale {panned?.Scale:0.00}, resize events: {resizes.Length} {string.Join(",", resizes)}]"));
            if (!(moved && stillSameItem && panned!.IsZoomed))
            {
                var panLog = await d.Page.EvaluateAsync<string[]>("() => window.__zoomLog ?? []");
                run.Note($"what the page saw since the viewer was opened ({panLog.Length} entries): " + string.Join(" | ", panLog.Take(60)));
            }

            run.Check(panned is { NoGaps: true }, "A6l. After panning there is still no black gap");

            // A quick flick sideways while zoomed pans (or stops at the edge); it is not a swipe to the next item.
            await d.SwipeAsync(size[0] * 0.9, spot.Y, size[0] * 0.1, spot.Y, 90);
            await Task.Delay(600, d.Token);
            run.Check(await ShownIdAsync(d) == shown.Asset.Id.ToString("D"), "A6l. A real quick flick while zoomed does not go to the next item");

            // A6l-4. A real double tap zooms out again (and the original stays: asked once only).
            await d.Page.EvaluateAsync(TapTimingScript);
            await d.TwoTapsPointAsync(spot.X, spot.Y);
            var out1 = await ZoomStillAsync(d);
            if (out1 is { IsZoomed: true })
            {
                await DoubleTapByDebugLinkAsync(d, spot);
                out1 = await ZoomStillAsync(d);
            }

            run.Check(out1 is { IsZoomed: false, Scale: 1 }, $"A6l. A double tap on a zoomed picture zooms out to normal size ({out1?.Scale:0.00}x)");
            run.Check(needed == (await RequestsOfAsync(d, originalUrl) == 1), "A6l. Zooming out does not ask for the original again, and zooming in again will not");

            // Where do the seconds of the sharper picture go? (printed; it asks for the file again, so it comes after the counting)
            if (needed && ups.Count > 0)
            {
                await ZoomTimingAsync(w, shown, ups[^1].Time);
            }

            // A6l-5. Two fingers: pinch out. The page is read while both fingers stay on the screen.
            // Plan A (Android 14 and newer): two REAL fingers made by Android's uinput tool. Plan B (older Android, no uinput): two touch points
            // sent through the WebView's debug link. The page sees the same touch events; same sizes and same limits for both.
            var method = PhoneTouch.ChoosePinchMethod(await d.App.ApiLevelAsync(d.Token), Environment.GetEnvironmentVariable("PL_CHECK_PINCH"));
            var fingers = method == PhoneTouch.PinchMethod.RealFingers ? "Two REAL fingers" : "Two fingers (touch events through the debug link)";
            run.Note(method == PhoneTouch.PinchMethod.RealFingers
                ? "pinch: Plan A, two real fingers on a virtual touch screen (Android's uinput, Android 14 or newer)"
                : "pinch: Plan B, two touch points sent through the WebView's debug link (this phone has no uinput touch: Android below 14)");
            var pinch = StartPinchAsync(d, method, display, spot.X, spot.Y, startGap: 60, endGap: 180, holdMs: 3000); // three times as far apart (CSS pixels)
            var held = await WaitForAsync(d, async () => (await ZoomOfAsync(d)) is { Scale: > 2.2 }, seconds: 12);
            var whileHeld = await ZoomOfAsync(d);
            run.Check(held && whileHeld is { Scale: > 2.2 and < 3.6 }, $"A6l. {fingers} moving apart (x3) zoom the picture while they are down: {whileHeld?.Scale:0.00}x (expected about 3x)");
            if (whileHeld?.Stage is { } stage)
            {
                var under = (X: (spot.X - stage.Left - whileHeld.Tx) / whileHeld.Scale, Y: (spot.Y - stage.Top - whileHeld.Ty) / whileHeld.Scale);
                var startedAt = (X: spot.X - rest.Stage!.Left, Y: spot.Y - rest.Stage.Top);
                run.Check(Math.Abs(under.X - startedAt.X) < 12 && Math.Abs(under.Y - startedAt.Y) < 12,
                    $"A6l. The point between the fingers stays between them ({Math.Abs(under.X - startedAt.X):0.0} / {Math.Abs(under.Y - startedAt.Y):0.0} px off)");
            }

            await d.ShotAsync("A6l-4-pinch-held");
            await pinch;
            var pinched = await ZoomStillAsync(d);
            run.Check(pinched is { IsZoomed: true, Scale: > 2.2 and < 3.6, NoGaps: true } && await ShownIdAsync(d) == shown.Asset.Id.ToString("D"),
                $"A6l. After the fingers lift the picture stays zoomed ({pinched?.Scale:0.00}x) with no gap, and the item did not change");

            // A6l-6. Pinch in past the smallest size: it springs back to normal size when the fingers lift.
            var pinchIn = StartPinchAsync(d, method, display, spot.X, spot.Y, startGap: 200, endGap: 20, holdMs: 2000);
            var low = double.MaxValue;
            var watchUntil = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < watchUntil && !pinchIn.IsCompleted)
            {
                low = Math.Min(low, (await ZoomOfAsync(d))?.Scale ?? low);
                await Task.Delay(100, d.Token);
            }

            await pinchIn;
            var back = await ZoomStillAsync(d);
            run.Check(low is < 1 and >= 0.6, $"A6l. While the fingers are down the picture may get a little smaller than normal size (smallest seen {low:0.00}x)");
            run.Check(back is { IsZoomed: false, Scale: 1, Tx: 0, Ty: 0 }, $"A6l. When the fingers lift it springs back to normal size ({back?.Scale:0.00}x)");
            await d.ShotAsync("A6l-5-after-pinch-in");

            // A6l-7. At normal size a real swipe goes to the next item again.
            await d.SwipeAsync(size[0] * 0.8, spot.Y, size[0] * 0.2, spot.Y, 250);
            run.Check(await WaitShownAsync(d, after.Asset.Id, 12), "A6l. After zooming out a real swipe goes to the next item again");
            await d.SwipeAsync(size[0] * 0.2, spot.Y, size[0] * 0.8, spot.Y, 250);
            run.Check(await WaitShownAsync(d, shown.Asset.Id, 12), "A6l. ...and back");

            // A6l-8. The real Back key closes the viewer while it is zoomed; a new viewer starts at normal size.
            await DoubleTapByDebugLinkAsync(d, spot);
            var again = await ZoomStillAsync(d);
            await d.BackAsync();
            run.Check(again is { IsZoomed: true } && !await d.ExistsAsync("viewer"), "A6l. The real Back key closes the viewer while the picture is zoomed");
            Assert(await OpenItemAsync(d, shown.Asset), "A6l. The viewer opens again");
            run.Check(await ZoomStillAsync(d) is { IsZoomed: false, Scale: 1 }, "A6l. A viewer that is opened again starts at normal size");

            // A6l-9. The time of the sharp original: two more zooms on two OTHER photos, then the rule (owner's decision after gate 3.9c).
            if (needed)
            {
                await MoreZoomSamplesAsync(w, shown, spot, samples);
                if (Emulator.IsTimeLimitJudged(d.Adb.Serial))
                {
                    var (passed, text) = ZoomTimeRule.Judge(samples);
                    run.Check(passed, text);
                }
                else
                {
                    // An emulator draws and decodes in software, so its time says nothing about a real phone: print it, do not judge it.
                    run.Note($"A6l. time until the original is on the picture: {string.Join("; ", samples.Select(s => s.Describe()))}. NOT judged: {d.Adb.Serial} is an emulator (the time rule is only for real phones)");
                }
            }
        }
        finally
        {
            await d.Page.EvaluateAsync("() => window.__tapCleanup?.()");
            await CloseViewerButtonAsync(d);
        }
    }


    // One zoom's time by the page's own clock: the finger lifting (adb's real double tap), the original asked, its last byte (the browser's
    // request timing), decoded and shown. Null when the original never came.
    private static async Task<ZoomSample?> ReadZoomSampleAsync(PhoneDriver d, LibraryItem item, double fingerUp)
    {
        var json = await d.Page.EvaluateAsync<JsonElement>("""
            () => {
                const s = document.querySelector('[data-testid=viewer-sharp]');
                if (!s || !s.dataset.loaded) return null;
                const path = s.dataset.src.split('?')[0];
                const e = performance.getEntriesByType('resource').filter(x => x.name.includes(path)).pop();
                return { asked: Number(s.dataset.asked), loaded: Number(s.dataset.loaded),
                         end: e ? e.responseEnd : null, bytes: e ? e.encodedBodySize : 0 };
            }
            """);
        if (json.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        double? end = json.GetProperty("end").ValueKind == JsonValueKind.Number ? json.GetProperty("end").GetDouble() : null;
        return ZoomSample.FromMarks(item.Asset.OriginalFileName, fingerUp, json.GetProperty("asked").GetDouble(), end,
            json.GetProperty("loaded").GetDouble(), json.GetProperty("bytes").GetDouble());
    }

    // A6l-9: zooms on OTHER photos until there are ZoomTimeRule.Samples zooms on as many different photos. Each: open the photo, wait for the
    // preview, a REAL double tap (adb), wait for the original, read the times, the real Back key closes the viewer. A photo whose double tap
    // was too slow for adb, or that is sharp enough without its original at this zoom, gives no sample: the next photo is tried (at most 8).
    private static async Task MoreZoomSamplesAsync(World w, LibraryItem first, (double X, double Y) spot, List<ZoomSample> samples)
    {
        var run = w.Run;
        var d = w.Driver;
        var candidates = w.Library.Flat
            .Where(item => item.Asset.Id != first.Asset.Id && IsReadyPhoto(item) && item.Asset.MimeType == "image/jpeg"
                && item.Asset.Width is > 0 && item.Asset.Height is > 0 && item.Asset.Height > item.Asset.Width
                && (long)item.Asset.Width.Value * item.Asset.Height.Value <= 25_000_000)
            .GroupBy(item => item.Asset.OriginalFileName, StringComparer.Ordinal).Select(group => group.First()) // different photos, also by name
            .Take(8)
            .ToList();

        foreach (var item in candidates)
        {
            if (samples.Count >= ZoomTimeRule.Samples)
            {
                break;
            }

            if (await d.ExistsAsync("viewer"))
            {
                await d.BackAsync();
                await d.WaitConditionAsync("document.querySelector('[data-testid=viewer]') === null", TimeSpan.FromSeconds(8));
            }

            if (!await OpenItemAsync(d, item.Asset))
            {
                run.Note($"A6l. {item.Asset.OriginalFileName}: the viewer did not open, next photo");
                continue;
            }

            await d.WaitConditionAsync("(() => { const i = document.querySelector('[data-testid=viewer-preview]'); return !!i && i.complete && i.naturalWidth > 0; })()", TimeSpan.FromSeconds(30));
            var rest = await ZoomStillAsync(d);
            await d.Page.EvaluateAsync("() => { performance.clearResourceTimings(); performance.setResourceTimingBufferSize(5000); }");
            await d.Page.EvaluateAsync(TapTimingScript);
            await d.TwoTapsPointAsync(spot.X, spot.Y);
            var events = await TapEventsAsync(d);
            var downs = events.Where(e => e.Kind == "down").ToList();
            var ups = events.Where(e => e.Kind == "up").ToList();
            var gap = downs.Count == 2 && ups.Count == 2 ? downs[1].Time - ups[0].Time : double.NaN;
            var zoomed = await ZoomStillAsync(d);
            await d.Page.EvaluateAsync("() => window.__tapCleanup?.()");
            if (double.IsNaN(gap) || gap > 300 || zoomed is not { IsZoomed: true } || rest is null)
            {
                run.Note($"A6l. {item.Asset.OriginalFileName}: adb's double tap did not zoom (gap {gap:0} ms), next photo");
                continue;
            }

            if (!ViewerCheck.ExpectedSharpNeeded(rest, zoomed.Scale))
            {
                run.Note($"A6l. {item.Asset.OriginalFileName}: at {zoomed.Scale:0.00}x the preview is sharp enough (no original asked for), next photo");
                continue;
            }

            if (!await WaitSharpAsync(d, 40) || await ReadZoomSampleAsync(d, item, ups[^1].Time) is not { } sample)
            {
                // The original never came: that is a zoom with no picture, which the rule must count as failed, not leave out.
                samples.Add(new ZoomSample(item.Asset.OriginalFileName, double.NaN, double.NaN, double.NaN, double.PositiveInfinity, 0));
                run.Note($"A6l. {item.Asset.OriginalFileName}: the original did not come within 40 s");
                continue;
            }

            samples.Add(sample);
            run.Note($"A6l. zoom {samples.Count} of {ZoomTimeRule.Samples}: {sample.Describe()}");
        }

        if (await d.ExistsAsync("viewer"))
        {
            await d.BackAsync();
            await d.WaitConditionAsync("document.querySelector('[data-testid=viewer]') === null", TimeSpan.FromSeconds(8));
        }
    }

    // Task 3.3f-2, timing of the sharper picture: where do the seconds go? Printed as notes (nothing is judged here).
    // The page's own clock (asked / loaded / the browser's request timing), the same link from the phone's curl (Wi-Fi and server only, the app is not in
    // it), the same link from this computer (server only), and the app's file proxy again through fetch() (no HTTP cache).
    private static async Task ZoomTimingAsync(World w, LibraryItem item, double lastTapUp)
    {
        var run = w.Run;
        var d = w.Driver;
        var json = await d.Page.EvaluateAsync<JsonElement>("""
            (id) => {
                const s = document.querySelector('[data-testid=viewer-sharp]');
                const path = s.dataset.src.split('?')[0];
                const e = performance.getEntriesByType('resource').filter(x => x.name.includes(path)).pop();
                return { asked: Number(s.dataset.asked), loaded: Number(s.dataset.loaded), src: s.dataset.src,
                         e: e ? { start: e.startTime, fetchStart: e.fetchStart, responseStart: e.responseStart, responseEnd: e.responseEnd, bytes: e.encodedBodySize } : null };
            }
            """, item.Asset.Id.ToString("D"));
        var asked = json.GetProperty("asked").GetDouble();
        var loaded = json.GetProperty("loaded").GetDouble();
        var src = json.GetProperty("src").GetString()!;
        if (json.GetProperty("e") is { ValueKind: JsonValueKind.Object } e)
        {
            var start = e.GetProperty("start").GetDouble();
            var first = e.GetProperty("responseStart").GetDouble();
            var last = e.GetProperty("responseEnd").GetDouble();
            var bytes = e.GetProperty("bytes").GetDouble();
            run.Note($"timing (page clock): double tap lifted -> original asked {asked - lastTapUp:0} ms; asked -> first byte {first - start:0} ms; first byte -> last byte {last - first:0} ms "
                + $"({bytes / 1048576.0:0.0} MB, {bytes / 1048576.0 / Math.Max((last - first) / 1000.0, 0.001):0.0} MB/s); last byte -> decoded and shown {loaded - last:0} ms; all together {loaded - lastTapUp:0} ms");
        }
        else
        {
            run.Note($"timing (page clock): double tap lifted -> original asked {asked - lastTapUp:0} ms; asked -> loaded {loaded - asked:0} ms (the browser has no timing entry for the request)");
        }

        // The same link, from the phone's own curl: Wi-Fi and the server, no app.
        var url = $"http://{w.PcAddress}:{w.PcPort}{src}";
        // Not every phone has curl (the Samsung had it, the Oppo with ColorOS 13 has not): then only this part is left out. Nothing here is judged.
        try
        {
            for (var i = 0; i < 2; i++)
            {
                var said = await d.Adb.RunAsync(["shell", $"curl -s -o /dev/null -w 'ttfb %{{time_starttransfer}} s, total %{{time_total}} s, %{{size_download}} bytes, %{{speed_download}} bytes/s' '{url}'"], d.Token);
                run.Note($"timing (phone curl, Wi-Fi + server, no app) run {i + 1}: {said.Trim()}");
            }
        }
        catch (VisualCheckException ex) when (ex.Message.Contains("curl: inaccessible or not found", StringComparison.Ordinal))
        {
            run.Note("timing (phone curl): this phone has no curl command, so this part is left out");
        }

        // The same link from this computer: the server alone.
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        for (var i = 0; i < 2; i++)
        {
            var clock = Stopwatch.StartNew();
            using var response = await http.GetAsync($"http://localhost:{w.PcPort}{src}", HttpCompletionOption.ResponseHeadersRead, d.Token);
            var headers = clock.ElapsedMilliseconds;
            var body = await response.Content.ReadAsByteArrayAsync(d.Token);
            run.Note($"timing (this computer, server only) run {i + 1}: headers {headers} ms, whole file {clock.ElapsedMilliseconds} ms, {body.Length / 1048576.0:0.0} MB, status {(int)response.StatusCode}");
        }

        // The app's file proxy, fetched again without the HTTP cache; then only the decode of the same bytes from memory.
        var fetches = await d.Page.EvaluateAsync<JsonElement>("""
            async (url) => {
                const out = [];
                for (let i = 0; i < 3; i++) {
                    const t0 = performance.now();
                    const r = await fetch(url, { cache: 'no-store' });
                    const t1 = performance.now();
                    const b = await r.arrayBuffer();
                    const t2 = performance.now();
                    out.push({ headers: t1 - t0, body: t2 - t1, bytes: b.byteLength });
                }
                const r = await fetch(url, { cache: 'no-store' });
                const blob = await r.blob();
                const decodes = [];
                for (let i = 0; i < 2; i++) {
                    const u = URL.createObjectURL(blob);
                    const img = new Image();
                    img.src = u;
                    const t0 = performance.now();
                    await img.decode();
                    decodes.push(performance.now() - t0);
                    URL.revokeObjectURL(u);
                }
                return { out, decodes };
            }
            """, src);
        var number = 0;
        foreach (var f in fetches.GetProperty("out").EnumerateArray())
        {
            number++;
            var bytes = f.GetProperty("bytes").GetDouble();
            var body = f.GetProperty("body").GetDouble();
            run.Note($"timing (through the app's file proxy, fetch, no cache) run {number}: headers {f.GetProperty("headers").GetDouble():0} ms, body {body:0} ms, {bytes / 1048576.0:0.0} MB, {bytes / 1048576.0 / Math.Max(body / 1000.0, 0.001):0.0} MB/s");
        }

        run.Note($"timing (decoding the same JPEG from memory, <img>.decode()): {string.Join(", ", fetches.GetProperty("decodes").EnumerateArray().Select(x => $"{x.GetDouble():0} ms"))}");
    }
    private static async Task<bool> WaitForAsync(PhoneDriver d, Func<Task<bool>> condition, int seconds)
    {
        var stopAt = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < stopAt)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(100, d.Token);
        }

        return await condition();
    }

    /// <summary>
    /// Presses two fingers at a point of the page, moves them apart (or together) in 12 steps of 40 ms, keeps them down for <paramref name="holdMs"/>,
    /// and lifts both. The returned task ends when the fingers are up; the caller reads the page while they are down. Sizes are CSS pixels.
    /// </summary>
    private static async Task StartPinchAsync(PhoneDriver d, PhoneTouch.PinchMethod method, (int Width, int Height) display, double cssX, double cssY, int startGap, int endGap, int holdMs)
    {
        const int Steps = 12;
        const int StepMs = 40;
        if (method == PhoneTouch.PinchMethod.RealFingers)
        {
            // uinput works in real screen pixels.
            var (cx, cy) = await d.View.ScreenPointAsync(cssX, cssY, d.Token);
            var ratio = await d.Page.EvaluateAsync<double>("() => window.devicePixelRatio");
            var script = PhoneTouch.PinchScript(new PhoneTouch.Pinch(
                display.Width, display.Height, cx, cy, (int)Math.Round(startGap * ratio), (int)Math.Round(endGap * ratio), Steps, StepMs, holdMs));
            await d.App.RunTouchScriptAsync(script, d.Token);
            return;
        }

        // The debug link works in CSS pixels of the page.
        var cdp = await d.Page.Context.NewCDPSessionAsync(d.Page);
        try
        {
            Task Fingers(string type, int gap) => cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
            {
                ["type"] = type,
                ["touchPoints"] = type == "touchEnd"
                    ? Array.Empty<object>()
                    : new object[] { new { x = cssX - (gap / 2.0), y = cssY, id = 0 }, new { x = cssX + (gap / 2.0), y = cssY, id = 1 } },
            });

            await Fingers("touchStart", startGap);
            foreach (var gap in PhoneTouch.GapsOf(startGap, endGap, Steps))
            {
                await Task.Delay(StepMs, d.Token);
                await Fingers("touchMove", gap);
            }

            await Task.Delay(holdMs, d.Token);
            await Fingers("touchEnd", endGap);
        }
        finally
        {
            await cdp.DetachAsync();
        }
    }

    // Two touches through the WebView's debug link (the same way as in check 2.5); used when adb's two taps are too slow for a double tap.
    private static async Task DoubleTapByDebugLinkAsync(PhoneDriver d, (double X, double Y) spot)
    {
        var cdp = await d.Page.Context.NewCDPSessionAsync(d.Page);
        try
        {
            for (var tap = 0; tap < 2; tap++)
            {
                await TouchAsync(cdp, "touchStart", spot.X, spot.Y);
                await Task.Delay(50, d.Token);
                await TouchAsync(cdp, "touchEnd", null, null);
                await Task.Delay(100, d.Token);
            }
        }
        finally
        {
            await cdp.DetachAsync();
        }

        await Task.Delay(400, d.Token);
    }
}
