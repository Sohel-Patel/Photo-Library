using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.3f-1, step A6k of check 3.3 on the real phone: a single tap (a REAL finger, <c>adb shell input tap</c>) on the picture hides the
/// top bar after the 300 ms double-tap wait, and the next tap shows it. A double tap, a tap on a button or on the question, a long press,
/// a move and a swipe do not toggle it; it stays hidden while the person swipes on; a video always shows its bar; the Back key still closes
/// the viewer. The dev library is only read.
/// An <c>input tap</c> starts a Java process on the phone, so two taps one after the other might be too slow for a double tap (on the owner phone: 67 ms apart, fast enough):
/// the page writes down the real gap. A gap of 300 ms or less is checked as a real double tap; a longer one is checked as "two single taps"
/// and the double tap is then tried with touch events sent through the WebView debug link (the phone's real WebView, not its touch screen).
/// </summary>
public sealed partial class PhonePhotosCheck
{
    // Writes down, for this viewer: when a finger went down and up (event time) and when the bar changed (same clock).
    private const string TapTimingScript = """
        () => {
            const viewer = document.querySelector('[data-testid=viewer]');
            window.__tapCleanup?.();
            window.__tapLog = [];
            const onDown = e => window.__tapLog.push({ n: 'down', t: e.timeStamp, x: e.clientX, y: e.clientY });
            const onUp = e => window.__tapLog.push({ n: 'up', t: e.timeStamp });
            viewer.addEventListener('pointerdown', onDown, true);
            viewer.addEventListener('pointerup', onUp, true);
            window.__barLog = [];
            const observer = new MutationObserver(() => { window.__barLog.push(viewer.dataset.controlsHidden); window.__tapLog.push({ n: 'bar', v: viewer.dataset.controlsHidden, t: performance.now() }); });
            observer.observe(viewer, { attributes: true, attributeFilter: ['data-controls-hidden'] });
            window.__tapCleanup = () => { viewer.removeEventListener('pointerdown', onDown, true); viewer.removeEventListener('pointerup', onUp, true); observer.disconnect(); };
        }
        """;

    private sealed record TapEvent(string Kind, double Time);

    private static async Task<ViewerCheck.Bar> BarOfAsync(PhoneDriver d) =>
        ViewerCheck.ParseBar(await d.Page.EvaluateAsync<JsonElement>(ViewerCheck.BarScript));

    private static async Task<IReadOnlyList<TapEvent>> TapEventsAsync(PhoneDriver d)
    {
        var json = await d.Page.EvaluateAsync<JsonElement>("() => window.__tapLog || []");
        return [.. json.EnumerateArray().Select(e => new TapEvent(e.GetProperty("n").GetString()!, e.GetProperty("t").GetDouble()))];
    }

    private static async Task<bool> WaitBarAsync(PhoneDriver d, bool hidden, int seconds = 8)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            var bar = await BarOfAsync(d);
            if (hidden ? bar.Hidden : bar.Shown)
            {
                return true;
            }

            await Task.Delay(100, d.Token);
        }

        var last = await BarOfAsync(d);
        return hidden ? last.Hidden : last.Shown;
    }

    // Makes the bar hidden (or shown) with a real tap when it is not yet.
    private static async Task SetBarAsync(PhoneDriver d, bool hidden, (double X, double Y) spot)
    {
        var bar = await BarOfAsync(d);
        if (hidden ? bar.Shown : bar.Hidden)
        {
            await d.TapPointAsync(spot.X, spot.Y);
            await WaitBarAsync(d, hidden);
        }
    }

    private static async Task ViewerTapsAsync(World w, LibraryItem firstJuly)
    {
        var run = w.Run;
        var d = w.Driver;
        var flat = w.Library.Flat;

        var start = -1;
        for (var i = Math.Max(1, firstJuly.FlatIndex); i + 2 < flat.Count && start < 0; i++)
        {
            if (Enumerable.Range(i - 1, 4).All(k => IsReadyPhoto(flat[k])))
            {
                start = i;
            }
        }

        if (start < 0)
        {
            run.Skip("A6k. The dev library has no run of 4 photos with previews: the tap steps are skipped");
            return;
        }

        var shown = flat[start];
        var after = flat[start + 1];
        var size = await d.Page.EvaluateAsync<double[]>("() => [innerWidth, innerHeight]");
        var spot = (X: size[0] * 0.5, Y: size[1] * 0.5); // the picture, away from the bar at the top and the control bar of a video
        var width = size[0];

        try
        {
            Assert(await OpenItemAsync(d, shown.Asset), "A6k. The viewer opens on a photo");
            await d.WaitConditionAsync($"document.querySelector('[data-testid=viewer-preview]')?.complete === true", TimeSpan.FromSeconds(30));
            var bar = await BarOfAsync(d);
            run.Check(bar.Shown, "A6k. A new viewer shows the bar");
            var before = bar.Geometry.Split('|')[..2];

            // A6k-1. One real tap hides the bar after the 300 ms wait. Nothing jumps.
            await d.Page.EvaluateAsync(TapTimingScript);
            await d.TapPointAsync(spot.X, spot.Y);
            var hidden = await WaitBarAsync(d, hidden: true);
            var events = await TapEventsAsync(d);
            var up = events.LastOrDefault(e => e.Kind == "up");
            var change = events.FirstOrDefault(e => e.Kind == "bar");
            var waited = up is null || change is null ? -1 : change.Time - up.Time;
            bar = await BarOfAsync(d);
            run.Check(hidden && bar.Hidden, $"A6k. A real tap on the picture hides the bar (opacity {bar.Opacity}, inert {bar.Inert}, aria-hidden {bar.Aria})");
            run.Check(waited is >= 280 and < 1200, $"A6k. It waited for a possible second tap first: {waited:0} ms from the finger lifting to the page changing (at least 280)");
            run.Check(bar.Geometry.Split('|')[..2].SequenceEqual(before), "A6k. Nothing jumps: the picture area and the picture stay exactly where they were");
            await d.ShotAsync("A6k-bar-hidden");

            // A6k-2. The next tap shows it.
            await d.Page.EvaluateAsync(TapTimingScript);
            await d.TapPointAsync(spot.X, spot.Y);
            var shownAgain = await WaitBarAsync(d, hidden: false);
            bar = await BarOfAsync(d);
            run.Check(shownAgain && bar.Shown && bar.Geometry.Split('|')[..2].SequenceEqual(before), "A6k. A second real tap shows the bar again, everything where it was");
            await d.ShotAsync("A6k-bar-shown");

            // A6k-3. A double tap leaves the bar alone.
            await d.Page.EvaluateAsync(TapTimingScript);
            await d.TwoTapsPointAsync(spot.X, spot.Y);
            await Task.Delay(1500, d.Token);
            events = await TapEventsAsync(d);
            var downs = events.Where(e => e.Kind == "down").ToList();
            var ups = events.Where(e => e.Kind == "up").ToList();
            bar = await BarOfAsync(d);
            if (downs.Count == 2 && ups.Count == 2)
            {
                var gap = downs[1].Time - ups[0].Time;
                if (gap <= 300)
                {
                    run.Check(bar.Shown && bar.Log == "", $"A6k. A REAL double tap (gap {gap:0} ms) leaves the bar alone ({bar.Log.Length} changes)");
                }
                else
                {
                    run.Note($"A6k. adb's two taps were {gap:0} ms apart (too slow for a double tap: an `input tap` starts a process on the phone); they count as two single taps");
                    run.Check(bar.Shown && bar.Log == "true,false", $"A6k. Two real taps {gap:0} ms apart are two single taps: hidden, then shown again ({bar.Log})");
                }
            }
            else
            {
                run.Check(false, $"A6k. Two real taps were seen by the page (down {downs.Count}, up {ups.Count})");
            }

            await DoubleTapThroughTheDebugLinkAsync(d, spot);

            // A6k-4. Things that are not a tap: long press, a move up, a tap on a button and on the question.
            await SetBarAsync(d, hidden: false, spot);
            await d.Page.EvaluateAsync(TapTimingScript);
            await d.SwipeAsync(spot.X, spot.Y, spot.X, spot.Y, 700); // a finger that stays down for 0.7 s
            await Task.Delay(1000, d.Token);
            run.Check((await BarOfAsync(d)).Log == "", "A6k. A real long press (0.7 s) is not a tap");
            await d.SwipeAsync(spot.X, spot.Y + 100, spot.X + 6, spot.Y - 60, 400);
            await Task.Delay(1000, d.Token);
            run.Check((await BarOfAsync(d)).Log == "" && await ShownIdAsync(d) == shown.Asset.Id.ToString("D"), "A6k. A real move up of 160 px is not a tap and does not change the item");

            await d.TapAsync("[data-testid=viewer-delete]");
            var asked = await d.WaitAsync("confirm-dialog", 8);
            await Task.Delay(700, d.Token);
            run.Check(asked && (await BarOfAsync(d)).Log == "", "A6k. A real tap on the Move-to-trash button opens the question and does not hide the bar");
            await d.TapAsync("[data-testid=confirm-title]");
            await Task.Delay(700, d.Token);
            run.Check(await d.ExistsAsync("confirm-dialog") && (await BarOfAsync(d)).Log == "", "A6k. A real tap on the text of the question does not hide the bar");
            await d.TapAsync("[data-testid=confirm-cancel]");
            await d.WaitConditionAsync("document.querySelector('[data-testid=confirm-dialog]') === null", TimeSpan.FromSeconds(8));
            await Task.Delay(700, d.Token);
            run.Check(!await d.ExistsAsync("confirm-dialog") && (await BarOfAsync(d)).Log == "" && await ShownIdAsync(d) == shown.Asset.Id.ToString("D"),
                "A6k. Cancel closes the question; the bar is still shown and the item did not change");

            // A6k-5. Hidden, the bar stays hidden when a real swipe goes to the next item and back.
            await SetBarAsync(d, hidden: true, spot);
            await d.Page.EvaluateAsync(TapTimingScript);
            await d.SwipeAsync(width * 0.8, spot.Y, width * 0.2, spot.Y, 250);
            var moved = await WaitShownAsync(d, after.Asset.Id, 10);
            await Task.Delay(800, d.Token);
            bar = await BarOfAsync(d);
            run.Check(moved && bar.Hidden && bar.Log == "", "A6k. A real swipe to the next item keeps the bar hidden, and the swipe is not a tap");
            await d.SwipeAsync(width * 0.2, spot.Y, width * 0.8, spot.Y, 250);
            run.Check(await WaitShownAsync(d, shown.Asset.Id, 10) && (await BarOfAsync(d)).Hidden, "A6k. Swiping back keeps it hidden");
            await d.ShotAsync("A6k-swiped-bar-hidden");

            // A6k-6. The Back key closes the viewer with the bar hidden (the same as before).
            await d.BackAsync();
            run.Check(!await d.ExistsAsync("viewer"), "A6k. The real Back key closes the viewer while the bar is hidden");
            Assert(await OpenItemAsync(d, shown.Asset), "A6k. The viewer opens again");
            run.Check((await BarOfAsync(d)).Shown, "A6k. A viewer that is opened again shows the bar");

            await VideoTapsAsync(w, spot);
        }
        finally
        {
            await d.Page.EvaluateAsync("() => window.__tapCleanup?.()");
            await CloseViewerButtonAsync(d);
        }
    }

    // The phone's real WebView gets two touches through the DevTools link (the same way as in check 2.5). Not the real touch screen.
    private static async Task DoubleTapThroughTheDebugLinkAsync(PhoneDriver d, (double X, double Y) spot)
    {
        var run = d.Run;
        try
        {
            await SetBarAsync(d, hidden: false, spot);
            var cdp = await d.Page.Context.NewCDPSessionAsync(d.Page);
            try
            {
                await d.Page.EvaluateAsync(TapTimingScript);
                for (var tap = 0; tap < 2; tap++)
                {
                    await TouchAsync(cdp, "touchStart", spot.X, spot.Y);
                    await Task.Delay(50, d.Token);
                    await TouchAsync(cdp, "touchEnd", null, null);
                    await Task.Delay(100, d.Token);
                }

                await Task.Delay(1200, d.Token);
                var bar = await BarOfAsync(d);
                run.Check(bar.Shown && bar.Log == "", $"A6k. A double tap sent through the WebView's debug link (touch events, 100 ms apart) leaves the bar alone ({bar.Log.Length} changes)");

                await d.Page.EvaluateAsync(TapTimingScript);
                await TouchAsync(cdp, "touchStart", spot.X, spot.Y);
                await Task.Delay(50, d.Token);
                await TouchAsync(cdp, "touchEnd", null, null);
                await WaitBarAsync(d, hidden: true);
                bar = await BarOfAsync(d);
                run.Check(bar.Hidden && bar.Log == "true", "A6k. One touch through the debug link hides the bar, once");
                await SetBarAsync(d, hidden: false, spot);
            }
            finally
            {
                await cdp.DetachAsync();
            }
        }
        catch (PlaywrightException ex)
        {
            run.Skip($"A6k. Touch events through the WebView's debug link are not possible here ({ex.Message.Split('\n')[0]})");
        }
    }

    private static Task TouchAsync(ICDPSession cdp, string type, double? x, double? y) =>
        cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
        {
            ["type"] = type,
            ["touchPoints"] = x is null ? Array.Empty<object>() : [new { x = x.Value, y = y!.Value }],
        });

    // A video always shows the bar and a tap on it belongs to the video; the photo after it is hidden again.
    private static async Task VideoTapsAsync(World w, (double X, double Y) spot)
    {
        var run = w.Run;
        var d = w.Driver;
        var flat = w.Library.Flat;
        var video = flat.FirstOrDefault(item => IsVideo(item.Asset));
        if (video is null)
        {
            run.Skip("A6k. The dev library has no video");
            return;
        }

        var neighbour = video.FlatIndex > 0 && IsReadyPhoto(flat[video.FlatIndex - 1]) ? flat[video.FlatIndex - 1]
            : video.FlatIndex + 1 < flat.Count && IsReadyPhoto(flat[video.FlatIndex + 1]) ? flat[video.FlatIndex + 1] : null;
        if (neighbour is null)
        {
            run.Skip("A6k. The first video has no photo next to it");
            return;
        }

        await CloseViewerButtonAsync(d);
        var videoIsNext = video.FlatIndex > neighbour.FlatIndex;
        var width = (await d.Page.EvaluateAsync<double[]>("() => [innerWidth]"))[0];
        Assert(await OpenItemAsync(d, neighbour.Asset), "A6k. The viewer opens on the photo next to the video");
        await d.WaitConditionAsync($"(() => {{ const s = ({SlideProbe.SlidesScript.Trim()})(); return s.includes('{video.Asset.Id:D}:true'); }})()", TimeSpan.FromSeconds(30));

        await SetBarAsync(d, hidden: true, spot);
        await d.SwipeAsync(width * (videoIsNext ? 0.8 : 0.2), spot.Y, width * (videoIsNext ? 0.2 : 0.8), spot.Y, 250);
        var onVideo = await WaitShownAsync(d, video.Asset.Id, 15);
        run.Check(onVideo && await WaitBarAsync(d, hidden: false), "A6k. A video always shows the bar, even when it was hidden on the photo before it");

        await d.WaitConditionAsync("(() => { const v = document.querySelector('[data-testid=viewer-video]'); return !!v && v.readyState >= 1; })()", TimeSpan.FromSeconds(40));
        await d.Page.EvaluateAsync("() => { const v = document.querySelector('[data-testid=viewer-video]'); v.muted = true; v.loop = true; }");
        await d.Page.EvaluateAsync(TapTimingScript);
        await d.TapPointAsync(spot.X, spot.Y - 80);
        await Task.Delay(1200, d.Token);
        var bar = await BarOfAsync(d);
        run.Check(bar.Shown && bar.Log == "", "A6k. A real tap on the video does not hide the bar (it belongs to the video)");
        await d.ShotAsync("A6k-video-tapped");
        await d.Page.EvaluateAsync("() => document.querySelector('[data-testid=viewer-video]').pause()");

        await d.SwipeAsync(width * (videoIsNext ? 0.2 : 0.8), spot.Y - 80, width * (videoIsNext ? 0.8 : 0.2), spot.Y - 80, 250);
        run.Check(await WaitShownAsync(d, neighbour.Asset.Id, 15) && await WaitBarAsync(d, hidden: true), "A6k. The photo after the video is hidden again (the person had hidden the bar)");
    }
}
