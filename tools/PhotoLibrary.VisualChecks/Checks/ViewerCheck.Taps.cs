using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.3f-1, step 8 of check 2.5: a single tap (a mouse click on the desktop, a touch on the phone size) on the picture hides the top bar
/// and the arrows, and the next tap shows them. The bar waits 300 ms to see if it is a double tap (which leaves it alone). A tap on a button,
/// the question dialog or a video, a long press, a move, a swipe and a second finger do not toggle it. Hidden: faded out, inert, nothing
/// jumps; it stays hidden while the person moves to other items; the Tab key shows it; Esc still closes; a new viewer shows it again.
/// </summary>
public sealed partial class ViewerCheck
{
    // What the page says about the bar. "log" = every change of data-controls-hidden since WatchBarAsync, in order (true,false,...).
    internal const string BarScript = """
        () => {
            const viewer = document.querySelector('[data-testid=viewer]');
            if (!viewer) { return null; }
            const bar = viewer.querySelector('.viewer-bar');
            const next = viewer.querySelector('[data-testid=viewer-next]');
            const rect = element => { const b = element.getBoundingClientRect(); return [b.x, b.y, b.width, b.height].map(n => Math.round(n * 10) / 10).join(','); };
            return {
                attr: viewer.dataset.controlsHidden,
                barOpacity: getComputedStyle(bar).opacity,
                barInert: bar.inert,
                barAria: bar.getAttribute('aria-hidden'),
                barTransition: getComputedStyle(bar).transitionDuration,
                nextOpacity: next ? getComputedStyle(next).opacity : null,
                nextInert: next ? next.inert : null,
                geometry: [viewer.querySelector('[data-testid=viewer-stage]'), viewer.querySelector('[data-testid=viewer-preview]'), bar].filter(Boolean).map(rect).join('|'),
                log: (window.__barLog || []).join(','),
                focus: document.activeElement?.dataset?.testid ?? '',
                focusInert: !!document.activeElement?.closest('[inert]'),
                focusInViewer: viewer.contains(document.activeElement),
            };
        }
        """;

    internal const string WatchBarScript = """
        () => {
            const viewer = document.querySelector('[data-testid=viewer]');
            window.__barLog = [];
            window.__barObserver?.disconnect();
            window.__barObserver = new MutationObserver(() => window.__barLog.push(viewer.dataset.controlsHidden));
            window.__barObserver.observe(viewer, { attributes: true, attributeFilter: ['data-controls-hidden'] });
        }
        """;

    internal sealed record Bar(string Attr, string Opacity, bool Inert, string? Aria, string Transition, string? NextOpacity, bool? NextInert,
        string Geometry, string Log, string Focus, bool FocusInert, bool FocusInViewer)
    {
        public bool Hidden => Attr == "true" && Opacity == "0" && Inert && Aria == "true";

        public bool Shown => Attr == "false" && Opacity == "1" && !Inert && Aria is null;
    }

    private static async Task<Bar> BarAsync(Ctx c) => ParseBar(await c.Page.EvaluateAsync<JsonElement>(BarScript));

    // The answer of BarScript (also used by the phone check 3.3). No viewer on the page: a bar that is neither shown nor hidden.
    internal static Bar ParseBar(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            return new Bar("none", "", false, null, "", null, null, "", "", "", false, false);
        }

        string Text(string name) => json.GetProperty(name).ValueKind == JsonValueKind.Null ? "" : json.GetProperty(name).ToString();
        return new Bar(Text("attr"), Text("barOpacity"), json.GetProperty("barInert").GetBoolean(),
            json.GetProperty("barAria").ValueKind == JsonValueKind.Null ? null : json.GetProperty("barAria").GetString(),
            Text("barTransition"), json.GetProperty("nextOpacity").ValueKind == JsonValueKind.Null ? null : Text("nextOpacity"),
            json.GetProperty("nextInert").ValueKind == JsonValueKind.Null ? null : json.GetProperty("nextInert").GetBoolean(),
            Text("geometry"), Text("log"), Text("focus"), json.GetProperty("focusInert").GetBoolean(), json.GetProperty("focusInViewer").GetBoolean());
    }

    private static Task WatchBarAsync(Ctx c) => c.Page.EvaluateAsync(WatchBarScript);

    // Waits until the bar is completely hidden (or shown), including the fade, and gives how long it took from now.
    private static async Task<(bool Done, long Milliseconds)> WaitBarAsync(Ctx c, bool hidden, int seconds = 5)
    {
        var watch = Stopwatch.StartNew();
        var done = await WaitUntilAsync(async () => await BarAsync(c) is { } bar && (hidden ? bar.Hidden : bar.Shown), seconds);
        return (done, watch.ElapsedMilliseconds);
    }

    // ----- Taps with the right tool for the size: the mouse on the desktop, a real touch (DevTools) on the phone size -----

    private static async Task TapAtAsync(Ctx c, double x, double y, int heldMs = 60)
    {
        if (c.Phone)
        {
            await TouchAsync(c, "touchStart", x, y);
            await Task.Delay(heldMs);
            await TouchAsync(c, "touchEnd", null, null);
        }
        else
        {
            await c.Page.Mouse.MoveAsync((float)x, (float)y);
            await c.Page.Mouse.DownAsync();
            await Task.Delay(heldMs);
            await c.Page.Mouse.UpAsync();
        }
    }

    // Two taps. gapMs = from the end of the first to the start of the second.
    private static async Task TwoTapsAsync(Ctx c, (double X, double Y) first, (double X, double Y) second, int gapMs)
    {
        await TapAtAsync(c, first.X, first.Y);
        await Task.Delay(gapMs);
        await TapAtAsync(c, second.X, second.Y);
    }

    // A place on the picture that is not a button, the bar or an arrow.
    private static (double X, double Y) PictureSpot(Ctx c, double dx = 0, double dy = 0) => (c.Size.Width * 0.5 + dx, c.Size.Height * 0.55 + dy);

    private static async Task TapsStepAsync(Ctx c, List<Item> order)
    {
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
            c.Run.Skip($"[{c.Size.Name}] taps: the dev library has no run of 4 photos with previews");
            return;
        }

        var shown = order[start];
        await OpenOnAsync(c, order, start);
        var spot = PictureSpot(c);

        // 1. A new viewer shows the bar.
        var bar = await BarAsync(c);
        c.Check(bar.Shown && bar.Log == "", "taps: a new viewer shows the bar (visible, not inert)");
        if (!c.Phone)
        {
            c.Check(bar.NextOpacity == "1" && bar.NextInert == false, "taps: and the arrows");
        }

        var before = bar.Geometry;

        // 2. One tap hides the bar after the 300 ms wait, with a fade, and nothing moves.
        await WatchBarAsync(c);
        var watch = Stopwatch.StartNew();
        await TapAtAsync(c, spot.X, spot.Y);
        var attrChanged = await WaitUntilAsync(async () => (await BarAsync(c)).Attr == "true", seconds: 5);
        var after = watch.ElapsedMilliseconds;
        c.Check(attrChanged && after >= 280 && after < 1500, $"taps: one tap hides the bar only after the double-tap wait ({after} ms after the tap went down; at least 280)");
        var done = await WaitBarAsync(c, hidden: true);
        bar = await BarAsync(c);
        c.Check(done.Done && bar.Hidden, $"taps: the bar is faded out, inert and hidden from screen readers (opacity {bar.Opacity}, inert {bar.Inert}, aria-hidden {bar.Aria})");
        if (!c.Phone)
        {
            c.Check(bar.NextOpacity == "0" && bar.NextInert == true, "taps: the arrows are hidden and inert too (computer)");
        }

        c.Check(bar.Geometry.Split('|')[..2].SequenceEqual(before.Split('|')[..2]), "taps: nothing jumps: the picture area and the picture stay exactly where they were");
        c.Check(bar.Log == "true", $"taps: the page changed once ({bar.Log})");
        await c.Run.ScreenshotAsync(c.Page, $"8-bar-hidden-{c.Size.Name}.png");

        // 3. A second tap shows it again.
        await WatchBarAsync(c);
        await TapAtAsync(c, spot.X, spot.Y);
        done = await WaitBarAsync(c, hidden: false);
        bar = await BarAsync(c);
        c.Check(done.Done && bar.Shown && bar.Log == "false", $"taps: a second tap shows the bar again ({bar.Log})");
        c.Check(bar.Geometry == before, "taps: and everything is where it was before");
        await c.Run.ScreenshotAsync(c.Page, $"8-bar-shown-{c.Size.Name}.png");

        // 4. A double tap (two taps close together) leaves the bar alone, shown or hidden.
        await WatchBarAsync(c);
        await TwoTapsAsync(c, spot, PictureSpot(c, 6, 4), gapMs: 100);
        await Task.Delay(900);
        bar = await BarAsync(c);
        c.Check(bar.Shown && bar.Log == "", $"taps: a double tap does not hide a shown bar ({bar.Log.Length} changes)");
        await TapAtAsync(c, spot.X, spot.Y);
        await WaitBarAsync(c, hidden: true);
        await WatchBarAsync(c);
        await TwoTapsAsync(c, spot, PictureSpot(c, -6, 4), gapMs: 100);
        await Task.Delay(900);
        bar = await BarAsync(c);
        c.Check(bar.Hidden && bar.Log == "", $"taps: a double tap does not show a hidden bar either ({bar.Log.Length} changes)");

        // 5. Two taps too far apart, or too slow, are two single taps (hide, then show).
        await TapAtAsync(c, spot.X, spot.Y);
        await WaitBarAsync(c, hidden: false); // back to shown
        await WatchBarAsync(c);
        await TwoTapsAsync(c, PictureSpot(c, -120, 0), PictureSpot(c, 120, 0), gapMs: 100);
        await Task.Delay(1000);
        bar = await BarAsync(c);
        c.Check(bar.Log == "true,false" && bar.Shown, $"taps: two taps 240 px apart are two single taps: hidden, then shown again ({bar.Log})");
        await WatchBarAsync(c);
        await TwoTapsAsync(c, spot, spot, gapMs: 450);
        await Task.Delay(1000);
        bar = await BarAsync(c);
        c.Check(bar.Log == "true,false" && bar.Shown, $"taps: two taps 450 ms apart are two single taps ({bar.Log})");

        // 6. Things that are not a tap.
        await WatchBarAsync(c);
        await TapAtAsync(c, spot.X, spot.Y, heldMs: 700);
        await Task.Delay(800);
        c.Check((await BarAsync(c)).Log == "", "taps: a long press (700 ms) is not a tap");

        if (c.Phone)
        {
            await FingerDownAsync(c, spot.X, spot.Y + 100);
            await FingerMoveAsync(c, spot.X, spot.X + 6, spot.Y + 100, spot.Y - 60, steps: 6, stepMs: 20);
            await FingerUpAsync(c);
        }
        else
        {
            await c.Page.Mouse.MoveAsync((float)spot.X, (float)spot.Y);
            await c.Page.Mouse.DownAsync();
            await c.Page.Mouse.MoveAsync((float)spot.X + 6, (float)spot.Y - 60, new MouseMoveOptions { Steps = 6 });
            await c.Page.Mouse.UpAsync();
        }

        await Task.Delay(800);
        bar = await BarAsync(c);
        c.Check(bar.Log == "" && await ShownIdAsync(c) == shown.Id, "taps: a move of 60 px (a pan or a vertical swipe) is not a tap");

        // 7. A tap on a button, and on the question dialog, hides nothing.
        await PressAsync(c, c.Page.GetByTestId("viewer-delete"));
        await c.Page.GetByTestId("confirm-dialog").WaitForAsync(new LocatorWaitForOptions { Timeout = 5000 });
        await Task.Delay(700);
        var dialog = await c.Page.GetByTestId("confirm-title").BoundingBoxAsync();
        c.Check((await BarAsync(c)).Log == "" && dialog is not null, "taps: a tap on the Move-to-trash button opens the question and does not hide the bar");
        if (dialog is not null)
        {
            await TapAtAsync(c, dialog.X + (dialog.Width / 2), dialog.Y + (dialog.Height / 2));
        }

        await Task.Delay(700);
        c.Check((await BarAsync(c)).Log == "" && await c.Page.GetByTestId("confirm-dialog").CountAsync() == 1, "taps: a tap on the question's text does not hide the bar");
        await PressAsync(c, c.Page.GetByTestId("confirm-cancel"));
        await Task.Delay(700);
        c.Check((await BarAsync(c)).Log == "" && await c.Page.GetByTestId("confirm-dialog").CountAsync() == 0 && await ShownIdAsync(c) == shown.Id,
            "taps: Cancel closes the question, the bar is still shown and the item did not change");

        if (!c.Phone)
        {
            await PressAsync(c, c.Page.GetByTestId("viewer-next"));
            await WaitUntilAsync(async () => await ShownIdAsync(c) == order[start + 1].Id);
            await Task.Delay(700);
            c.Check((await BarAsync(c)).Log == "", "taps: a click on the Next arrow changes the item and does not hide the bar");
            await PressAsync(c, c.Page.GetByTestId("viewer-previous"));
            await WaitUntilAsync(async () => await ShownIdAsync(c) == shown.Id);
        }

        // 8. Hidden, the bar stays hidden while the person moves on (a swipe on the phone size, the key on the desktop).
        await TapAtAsync(c, spot.X, spot.Y);
        await WaitBarAsync(c, hidden: true);
        await WatchBarAsync(c);
        var moved = await MoveAsync(c, forward: true, byGesture: true, expectedId: order[start + 1].Id);
        await Task.Delay(500);
        bar = await BarAsync(c);
        c.Check(moved && bar.Hidden && bar.Log == "", $"taps: moving to the next item ({(c.Phone ? "a swipe" : "the Right key")}) keeps the bar hidden");
        moved = await MoveAsync(c, forward: false, byGesture: true, expectedId: shown.Id);
        c.Check(moved && (await BarAsync(c)).Hidden, "taps: and so does moving back");

        // 9. A tap that ends a swipe is not a tap (phone size: real touch swipe from the shown bar).
        if (c.Phone)
        {
            await TapAtAsync(c, spot.X, spot.Y);
            await WaitBarAsync(c, hidden: false);
            await WatchBarAsync(c);
            await SwipeAsync(c, c.Size.Width * 0.8, c.Size.Height * 0.65, c.Size.Width * 0.2, c.Size.Height * 0.65);
            await WaitUntilAsync(async () => await ShownIdAsync(c) == order[start + 1].Id, seconds: 8);
            await Task.Delay(600);
            c.Check((await BarAsync(c)).Log == "", "taps: a swipe that goes to the next item does not toggle the bar");
            await MoveAsync(c, forward: false, byGesture: false, expectedId: shown.Id);
            await TapAtAsync(c, spot.X, spot.Y);
            await WaitBarAsync(c, hidden: true);
        }

        // 10. The Tab key shows a hidden bar and puts the focus on a button that can be used.
        await c.Page.Keyboard.PressAsync("Tab");
        done = await WaitBarAsync(c, hidden: false);
        bar = await BarAsync(c);
        c.Check(done.Done && bar.Focus == "viewer-close" && !bar.FocusInert && bar.FocusInViewer, $"taps: the Tab key shows the hidden bar and focuses its first button ({bar.Focus})");
        await TapAtAsync(c, spot.X, spot.Y);
        await WaitBarAsync(c, hidden: true);
        await c.Page.Keyboard.PressAsync("Shift+Tab");
        done = await WaitBarAsync(c, hidden: false);
        bar = await BarAsync(c);
        c.Check(done.Done && bar.Focus != "" && !bar.FocusInert && bar.FocusInViewer, $"taps: Shift+Tab shows it and focuses its last button ({bar.Focus})");

        // 11. A button in the bar is not focused while the bar is hidden (the focus leaves it).
        await c.Page.GetByTestId("viewer-close").FocusAsync();
        await TapAtAsync(c, spot.X, spot.Y);
        await WaitBarAsync(c, hidden: true);
        bar = await BarAsync(c);
        c.Check(!bar.FocusInert && bar.FocusInViewer, $"taps: when the bar hides, the focus is not left on a hidden button ({bar.Focus.Length} chars)");

        // 12. Esc still closes the viewer with the bar hidden; a new viewer shows the bar again.
        await c.Page.Keyboard.PressAsync("Escape");
        c.Check(await WaitUntilAsync(async () => !await ViewerIsOpenAsync(c)), "taps: Esc closes the viewer while the bar is hidden");
        await ReloadGridAsync(c);
        await ScrollGridAsync(c, 0);
        await OpenAsync(c, order[0].Id);
        bar = await BarAsync(c);
        c.Check(bar.Shown, "taps: a viewer that is opened again shows the bar");
        await CloseViewerAsync(c);

        await ReducedMotionTapAsync(c, order, start);
        await VideoTapsAsync(c, order);
    }

    // Opens the viewer on order[start] (the walk uses the keys: fast, and the bar is not touched).
    private static async Task OpenOnAsync(Ctx c, List<Item> order, int start)
    {
        await ReloadGridAsync(c);
        await ScrollGridAsync(c, 0);
        await OpenAsync(c, order[0].Id);
        for (var k = 1; k <= start; k++)
        {
            if (!await MoveAsync(c, forward: true, byGesture: false, expectedId: order[k].Id))
            {
                c.Check(false, $"[taps] could not walk to item {k + 1}");
                return;
            }
        }
    }

    // "prefers-reduced-motion": the bar hides and shows at once (no fade).
    private static async Task ReducedMotionTapAsync(Ctx c, List<Item> order, int start)
    {
        await c.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.Reduce });
        try
        {
            await OpenOnAsync(c, order, start);
            var spot = PictureSpot(c);
            var bar = await BarAsync(c);
            c.Check(bar.Transition.Split(',').All(part => part.Trim() == "0s"), $"taps: with reduced motion the bar has no fade (transition {bar.Transition})");
            await TapAtAsync(c, spot.X, spot.Y);
            var done = await WaitBarAsync(c, hidden: true);
            c.Check(done.Done, $"taps: with reduced motion a tap still hides the bar ({done.Milliseconds} ms)");
            await CloseViewerAsync(c);
        }
        finally
        {
            await c.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.NoPreference });
        }
    }

    // A video always shows its bar, and a tap on it belongs to the video. After a video the next photo is hidden again.
    private static async Task VideoTapsAsync(Ctx c, List<Item> order)
    {
        var video = order.FirstOrDefault(item => item.IsVideo);
        if (video is null)
        {
            c.Run.Skip($"[{c.Size.Name}] taps on a video: the dev library has no video");
            return;
        }

        var index = order.IndexOf(video);
        var neighbourIndex = index > 0 && IsReadyPhoto(order[index - 1]) ? index - 1 : index + 1 < order.Count && IsReadyPhoto(order[index + 1]) ? index + 1 : -1;
        if (neighbourIndex < 0)
        {
            c.Run.Skip($"[{c.Size.Name}] taps on a video: the first video has no photo next to it");
            return;
        }

        var neighbour = order[neighbourIndex];
        var forward = index > neighbourIndex;
        await ReloadGridAsync(c);
        await c.Page.Locator($"[data-month='{neighbour.Month}']").ScrollIntoViewIfNeededAsync();
        var cell = c.Page.Locator($"[data-testid=timeline] [data-asset='{neighbour.Id}']");
        if (!await TimelineCheck.WaitUntilCountAsync(cell, 1, timeoutSeconds: 30))
        {
            c.Run.Skip($"[{c.Size.Name}] taps on a video: the photo next to it is not loaded");
            return;
        }

        await OpenAsync(c, neighbour.Id);
        var spot = PictureSpot(c);

        // The bar is hidden on the photo; the video next to it shows it; the photo after it is hidden again.
        await TapAtAsync(c, spot.X, spot.Y);
        await WaitBarAsync(c, hidden: true);
        c.Check(await MoveAsync(c, forward, byGesture: true, expectedId: video.Id), "taps: moving on goes to the video");
        c.Check((await WaitBarAsync(c, hidden: false)).Done, "taps: a video always shows the bar, even when it was hidden on the photo before");

        await c.Page.EvaluateAsync($"() => {{ const v = {VideoElementScript}; v.muted = true; v.loop = true; }}");
        await WatchBarAsync(c);
        await TapAtAsync(c, spot.X, spot.Y - 80);
        await Task.Delay(900);
        c.Check((await BarAsync(c)).Log == "" && (await BarAsync(c)).Shown, "taps: a tap on a video does not hide the bar (it belongs to the video)");
        // The click gave the video the keyboard focus, and the viewer leaves the arrow keys to a video that has it (by design): take it back.
        await c.Page.EvaluateAsync($"() => {{ {VideoElementScript}.pause(); document.querySelector('[data-testid=viewer]').focus(); }}");

        c.Check(await MoveAsync(c, !forward, byGesture: true, expectedId: neighbour.Id), "taps: moving back goes to the photo");
        c.Check((await WaitBarAsync(c, hidden: true)).Done, "taps: the photo after the video is hidden again (the person had hidden the bar)");
        await CloseViewerAsync(c);
    }
}
