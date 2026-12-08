using System.Text.Json;
using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.3f-2, step 9 of check 2.5: zoom. Desktop (1280 x 800): a double click zooms in around the point and again zooms out, Ctrl + wheel
/// zooms around the mouse (the browser's own page zoom stays), a mouse drag pans and stops at the picture's edges, a plain wheel does
/// nothing. Phone size (touch): double tap, a pinch with two fingers (the point between the fingers stays under them, past the ends the
/// zoom springs back), one finger pans (and does not swipe), after a pinch back to normal size the swipe works again. Both: the sharper
/// picture (the original of a JPEG) is asked for only when the zoom needs it and only once, it has the shape of the preview, a HEIC
/// photo never asks for an original, a broken original leaves the preview (no "failed" mark), a video cannot zoom, the arrow keys go to
/// the next item at normal size, a resize resets the zoom, reduced motion has no animation.
/// </summary>
public sealed partial class ViewerCheck
{
    // What the page says about the zoom of the shown slide.
    internal const string ZoomScript = """
        () => {
            const viewer = document.querySelector('[data-testid=viewer]');
            if (!viewer) { return null; }
            const stage = viewer.querySelector('[data-testid=viewer-stage]');
            const layer = stage ? stage.querySelector(':scope > .viewer-zoom') : null;
            const preview = viewer.querySelector('[data-testid=viewer-preview]');
            const sharp = viewer.querySelector('[data-testid=viewer-sharp]');
            const rect = r => ({ left: r.left, top: r.top, width: r.width, height: r.height });
            let a = 1, e = 0, f = 0, transition = '';
            if (layer) {
                const style = getComputedStyle(layer);
                transition = style.transitionDuration;
                if (style.transform !== 'none') { const m = new DOMMatrixReadOnly(style.transform); a = m.a; e = m.e; f = m.f; }
            }
            let picture = null;
            if (preview && preview.naturalWidth > 0) {
                const r = preview.getBoundingClientRect();
                const k = Math.min(r.width / preview.naturalWidth, r.height / preview.naturalHeight);
                const w = preview.naturalWidth * k, h = preview.naturalHeight * k;
                picture = { left: r.left + (r.width - w) / 2, top: r.top + (r.height - h) / 2, width: w, height: h };
            }
            return {
                zoomed: viewer.dataset.zoomed ?? '', current: viewer.dataset.current ?? '', scale: a, tx: e, ty: f, hasLayer: !!layer, transition,
                stage: stage ? rect(stage.getBoundingClientRect()) : null, picture,
                previewW: preview ? preview.naturalWidth : 0, previewH: preview ? preview.naturalHeight : 0,
                sharp: sharp ? { hasSrc: sharp.hasAttribute('src'), asked: sharp.dataset.asked ?? '', loaded: sharp.classList.contains('loaded'),
                                 w: sharp.naturalWidth, h: sharp.naturalHeight, opacity: Number(getComputedStyle(sharp).opacity) } : null,
                failed: stage ? stage.classList.contains('failed') : false,
                visualScale: window.visualViewport ? window.visualViewport.scale : 1, innerWidth: window.innerWidth, dpr: window.devicePixelRatio,
            };
        }
        """;

    internal sealed record Box(double Left, double Top, double Width, double Height)
    {
        public double Right => Left + Width;

        public double Bottom => Top + Height;

        public double CenterX => Left + (Width / 2);

        public double CenterY => Top + (Height / 2);
    }

    internal sealed record SharpState(bool HasSrc, string Asked, bool Loaded, double Width, double Height, double Opacity);

    internal sealed record ZoomState(
        string Zoomed, string Current, double Scale, double Tx, double Ty, bool HasLayer, string Transition, Box? Stage, Box? Picture,
        double PreviewW, double PreviewH, SharpState? Sharp, bool Failed, double VisualScale, double InnerWidth, double Dpr)
    {
        public bool IsZoomed => Zoomed == "true";

        // Where the picture would be at 1x (the fit of the preview in the picture area).
        public Box? Rest => Stage is null || PreviewW <= 0
            ? null
            : FitOn(Stage, PreviewW, PreviewH);

        // The picture shows no black beyond its edges: in a direction where it is bigger than the picture area it covers the area,
        // in a direction where it is smaller it is in the middle.
        public bool NoGaps => Stage is not null && Picture is not null && AxisOk(Picture.Left, Picture.Right, Picture.Width, Stage.Left, Stage.Right, Stage.Width)
            && AxisOk(Picture.Top, Picture.Bottom, Picture.Height, Stage.Top, Stage.Bottom, Stage.Height);

        private static bool AxisOk(double low, double high, double size, double stageLow, double stageHigh, double stageSize) =>
            size > stageSize + 1.5
                ? low <= stageLow + 1.5 && high >= stageHigh - 1.5
                : Math.Abs(((low + high) / 2) - ((stageLow + stageHigh) / 2)) <= 1.5;

        public static Box FitOn(Box stage, double imageWidth, double imageHeight)
        {
            var ratio = Math.Min(stage.Width / imageWidth, stage.Height / imageHeight);
            var width = imageWidth * ratio;
            var height = imageHeight * ratio;
            return new Box(stage.Left + ((stage.Width - width) / 2), stage.Top + ((stage.Height - height) / 2), width, height);
        }
    }

    private static async Task<ZoomState?> ZoomAsync(Ctx c)
    {
        var json = await c.Page.EvaluateAsync<JsonElement>(ZoomScript);
        return ParseZoom(json);
    }

    // The answer of ZoomScript (also used by the phone check 3.3).
    internal static ZoomState? ParseZoom(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        static Box? BoxOf(JsonElement element) => element.ValueKind != JsonValueKind.Object
            ? null
            : new Box(element.GetProperty("left").GetDouble(), element.GetProperty("top").GetDouble(), element.GetProperty("width").GetDouble(), element.GetProperty("height").GetDouble());

        SharpState? sharp = null;
        if (json.GetProperty("sharp") is { ValueKind: JsonValueKind.Object } s)
        {
            sharp = new SharpState(s.GetProperty("hasSrc").GetBoolean(), s.GetProperty("asked").GetString() ?? "", s.GetProperty("loaded").GetBoolean(),
                s.GetProperty("w").GetDouble(), s.GetProperty("h").GetDouble(), s.GetProperty("opacity").GetDouble());
        }

        return new ZoomState(json.GetProperty("zoomed").GetString() ?? "", json.GetProperty("current").GetString() ?? "", json.GetProperty("scale").GetDouble(),
            json.GetProperty("tx").GetDouble(), json.GetProperty("ty").GetDouble(), json.GetProperty("hasLayer").GetBoolean(), json.GetProperty("transition").GetString() ?? "",
            BoxOf(json.GetProperty("stage")), BoxOf(json.GetProperty("picture")), json.GetProperty("previewW").GetDouble(), json.GetProperty("previewH").GetDouble(),
            sharp, json.GetProperty("failed").GetBoolean(), json.GetProperty("visualScale").GetDouble(), json.GetProperty("innerWidth").GetDouble(), json.GetProperty("dpr").GetDouble());
    }

    // The expected scale of a double tap, worked out here again (not read from the page): fills the screen, at least 2x, at most 4x.
    internal static double ExpectedDoubleTapScale(ZoomState rest) =>
        Math.Clamp(Math.Max(Math.Max(rest.Stage!.Width / rest.Rest!.Width, rest.Stage.Height / rest.Rest.Height), 2), 2, 4);

    // The preview is stretched past its own pixels (the rule of viewer-zoom.js, worked out here again).
    internal static bool ExpectedSharpNeeded(ZoomState rest, double scale) => scale * rest.Rest!.Width * rest.Dpr > rest.PreviewW;

    // Waits until the zoom stops changing (animation over) and gives it.
    private static async Task<ZoomState?> ZoomStillAsync(Ctx c, int seconds = 4)
    {
        ZoomState? last = null;
        var stopAt = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < stopAt)
        {
            await Task.Delay(130);
            var now = await ZoomAsync(c);
            if (now is not null && last is not null && Math.Abs(now.Scale - last.Scale) < 0.001 && Math.Abs(now.Tx - last.Tx) < 0.1 && Math.Abs(now.Ty - last.Ty) < 0.1)
            {
                return now;
            }

            last = now;
        }

        return last;
    }

    private static async Task<bool> WaitPreviewAsync(Ctx c) =>
        await WaitUntilAsync(async () => await ZoomAsync(c) is { PreviewW: > 0, Picture: not null }, seconds: 20);

    // The first photo (in grid order) that is a JPEG with a preview, not bigger than 25 MP; portrait or landscape as asked.
    private static IEnumerable<Item> JpegPhotos(List<Item> order, bool? portrait) =>
        order.Where(item => IsReadyPhoto(item) && item.Asset.MimeType == "image/jpeg" && item.Asset.Width is > 0 && item.Asset.Height is > 0
            && (long)item.Asset.Width.Value * item.Asset.Height.Value <= 25_000_000
            && (portrait is null || (item.Asset.Height > item.Asset.Width) == portrait));

    // Opens the viewer on an item (scrolls its month into view first). False when its cell was not there.
    private static async Task<bool> OpenItemAsync(Ctx c, Item item)
    {
        await ReloadGridAsync(c);
        await c.Page.Locator($"[data-month='{item.Month}']").ScrollIntoViewIfNeededAsync();
        var cell = c.Page.Locator($"[data-testid=timeline] [data-asset='{item.Id}']");
        if (!await TimelineCheck.WaitUntilCountAsync(cell, 1, timeoutSeconds: 30))
        {
            return false;
        }

        await OpenAsync(c, item.Id);
        return item.Asset.Urls.Preview is null || await WaitPreviewAsync(c);
    }

    private static int OriginalRequests(Ctx c, Item item) =>
        c.PhotoOriginalRequests.Count(path => path == PathOf(item.Asset.Urls.Original));

    private static Task DoubleTapAsync(Ctx c, (double X, double Y) spot) => TwoTapsAsync(c, spot, (spot.X + 2, spot.Y + 1), gapMs: 90);

    // ----- Two fingers (Chrome DevTools touch events, phone size only) -----

    // Two fingers go down at (cx -/+ gap/2, cy) and move apart or together in equal steps to (cx -/+ endGap/2, cy), then rest. They stay down.
    private static async Task PinchAsync(Ctx c, double cx, double cy, double startGap, double endGap, int steps = 10, int stepMs = 30)
    {
        await TouchPointsAsync(c, "touchStart", (cx - (startGap / 2), cy), (cx + (startGap / 2), cy));
        await Task.Delay(60);
        for (var i = 1; i <= steps; i++)
        {
            var gap = startGap + ((endGap - startGap) * i / steps);
            await Task.Delay(stepMs);
            await TouchPointsAsync(c, "touchMove", (cx - (gap / 2), cy), (cx + (gap / 2), cy));
        }

        await Task.Delay(100);
    }

    private static async Task LiftFingersAsync(Ctx c)
    {
        await TouchPointsAsync(c, "touchEnd");
        await Task.Delay(150);
    }

    // ----- The step -----

    private static async Task ZoomStepAsync(Ctx c, List<Item> order)
    {
        var jpegs = JpegPhotos(order, portrait: true).Concat(JpegPhotos(order, portrait: false)).Distinct().ToList();
        if (jpegs.Count == 0)
        {
            c.Run.Skip($"[{c.Size.Name}] zoom: the dev library has no JPEG photo with a preview");
            return;
        }

        Item? main = null;
        foreach (var candidate in jpegs.Take(4))
        {
            if (await OpenItemAsync(c, candidate))
            {
                main = candidate;
                break;
            }
        }

        if (main is null)
        {
            c.Check(false, "zoom: a JPEG photo could be opened");
            return;
        }

        var spot = PictureSpot(c);
        var rest = await ZoomAsync(c);
        c.Check(rest is { HasLayer: true, Zoomed: "", Scale: 1 } && rest.Sharp is not null, $"zoom: a photo has a zoom layer, is at normal size, and has a sharp picture waiting ({Math.Round(rest?.PreviewW ?? 0)} x {Math.Round(rest?.PreviewH ?? 0)} preview)");
        c.Check(rest?.Sharp is { HasSrc: false, Asked: "" } && OriginalRequests(c, main) == 0,
            "zoom: before anybody zooms the sharp picture has no src and the original is not asked for");
        if (rest?.Rest is null)
        {
            return;
        }

        await c.Run.ScreenshotAsync(c.Page, $"9-zoom-normal-{c.Size.Name}.png");
        c.Run.Note($"zoom: the photo is {main.Asset.Width} x {main.Asset.Height} ({(main.Asset.Height > main.Asset.Width ? "portrait" : "landscape")}), its preview {rest.PreviewW} x {rest.PreviewH}, the picture area {Math.Round(rest.Stage!.Width)} x {Math.Round(rest.Stage.Height)}, pixel ratio {rest.Dpr}");

        // 1. Double tap / double click: in around the point, to fill the screen but at least 2x; the bar stays as it is.
        await WatchBarAsync(c);
        await DoubleTapAsync(c, spot);
        var zoomed = await ZoomStillAsync(c);
        var wanted = ExpectedDoubleTapScale(rest);
        c.Check(zoomed is { IsZoomed: true } && Math.Abs(zoomed.Scale - wanted) < 0.02, $"zoom: a double {(c.Phone ? "tap" : "click")} zooms to {wanted:0.00}x (page says {zoomed?.Scale:0.00}x)");
        c.Check(zoomed?.NoGaps == true, "zoom: the zoomed picture leaves no black beyond its edges");
        if (zoomed?.Picture is not null)
        {
            // The tapped point stays where it was in a direction where the picture does not have to move to reach its edges.
            var before = (X: spot.X, Y: spot.Y);
            var restBox = rest.Rest;
            var pointX = (before.X - restBox.Left) / restBox.Width;
            var pointY = (before.Y - restBox.Top) / restBox.Height;
            var afterX = zoomed.Picture.Left + (pointX * zoomed.Picture.Width);
            var afterY = zoomed.Picture.Top + (pointY * zoomed.Picture.Height);
            var xStays = Math.Abs(afterX - before.X) <= 1.5;
            var yStays = Math.Abs(afterY - before.Y) <= 1.5;
            c.Check(xStays || yStays, $"zoom: the tapped point stays under the finger / mouse in at least one direction (x moved {afterX - before.X:0.0} px, y moved {afterY - before.Y:0.0} px; the other one meets the picture's edge)");
        }

        var bar = await BarAsync(c);
        c.Check(bar.Shown && bar.Log == "", $"zoom: the double {(c.Phone ? "tap" : "click")} leaves the bar alone ({bar.Log.Length} changes)");
        await c.Run.ScreenshotAsync(c.Page, $"9-zoom-in-{c.Size.Name}.png");

        // 2. The sharper picture: asked for only when the preview would be stretched past its own pixels, and only once.
        var needed = zoomed is not null && ExpectedSharpNeeded(rest, zoomed.Scale);
        var requested = OriginalRequests(c, main);
        if (needed)
        {
            await WaitUntilAsync(async () => (await ZoomAsync(c))?.Sharp is { Loaded: true }, seconds: 15);
            zoomed = await ZoomAsync(c);
            c.Check(requested == 1 && zoomed?.Sharp is { HasSrc: true, Loaded: true, Opacity: 1 }, $"zoom: at {zoomed?.Scale:0.00}x the preview is stretched, so the original was asked for ONCE ({requested} request) and has faded in");
            var shape = zoomed?.Sharp is { } sharp ? (sharp.Width / sharp.Height, rest.PreviewW / rest.PreviewH) : (0, 1);
            c.Check(Math.Abs(shape.Item1 - shape.Item2) / shape.Item2 < 0.01, $"zoom: the sharp picture has the shape of the preview ({zoomed?.Sharp?.Width} x {zoomed?.Sharp?.Height}), so it is upright too");
        }
        else
        {
            c.Check(requested == 0 && zoomed?.Sharp is { HasSrc: false }, $"zoom: at {zoomed?.Scale:0.00}x the preview is still sharp enough, so no original is asked for ({requested} requests)");
        }

        // 3. Double tap again: back to normal size, with no leftover transform.
        await DoubleTapAsync(c, spot);
        var back = await ZoomStillAsync(c);
        c.Check(back is { Zoomed: "", Scale: 1, Tx: 0, Ty: 0 }, "zoom: a second double tap goes back to normal size");

        if (c.Phone)
        {
            await PinchStepAsync(c, order, main, spot);
        }
        else
        {
            await WheelAndDragStepAsync(c, main, spot);
        }

        await ItemChangeAndResizeAsync(c, order, main, spot);
        await HeicStepAsync(c, order, spot);
        await BrokenOriginalStepAsync(c, jpegs, main);
        await VideoZoomStepAsync(c, order, spot);
        await ReducedMotionZoomAsync(c, main, spot);
        await CloseViewerAsync(c);
        await LoadingTextStepAsync(c, main);
    }

    // "Loading..." / "Moving to trash..." is outside the bar, so it stays on the screen when a tap hides the bar. Its text is forced on here
    // (a real load is too short to look at), with the bar hidden, and put back.
    internal const string LoadingTextScript = """
        () => {
            const s = document.querySelector('[data-testid=viewer-status]');
            const was = { hidden: s.hidden, text: s.textContent };
            s.hidden = false;
            s.textContent = 'Loading...';
            const r = s.getBoundingClientRect();
            const style = getComputedStyle(s);
            const v = document.querySelector('[data-testid=viewer]').getBoundingClientRect();
            const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
            const result = {
                wasHidden: was.hidden, wasEmpty: was.text === '', display: style.display, opacity: Number(style.opacity), insideBar: !!s.closest('.viewer-bar'),
                barOpacity: Number(getComputedStyle(document.querySelector('.viewer-bar')).opacity),
                left: r.left, right: r.right, bottom: r.bottom, width: r.width, centerX: (r.left + r.right) / 2, viewerWidth: v.width, viewerHeight: v.height,
                visible: !!hit && (hit === s || s.contains(hit)) || style.pointerEvents === 'none',
            };
            s.hidden = was.hidden;
            s.textContent = was.text;
            return result;
        }
        """;

    private static async Task LoadingTextStepAsync(Ctx c, Item main)
    {
        if (!await OpenItemAsync(c, main))
        {
            return;
        }

        var spot = PictureSpot(c);
        await TapAtAsync(c, spot.X, spot.Y);
        var hidden = await WaitBarAsync(c, hidden: true);
        c.Check(hidden.Done, "loading text: the bar is hidden by a tap");

        // Show the text for a moment: measure it, and take a picture while it is on the screen.
        await c.Page.EvaluateAsync("() => { const s = document.querySelector('[data-testid=viewer-status]'); s.hidden = false; s.textContent = 'Loading...'; }");
        await c.Run.ScreenshotAsync(c.Page, $"9-loading-text-bar-hidden-{c.Size.Name}.png");
        await c.Page.EvaluateAsync("() => { const s = document.querySelector('[data-testid=viewer-status]'); s.hidden = true; s.textContent = ''; }");

        var json = await c.Page.EvaluateAsync<JsonElement>(LoadingTextScript);
        c.Check(json.GetProperty("wasHidden").GetBoolean() && json.GetProperty("wasEmpty").GetBoolean(), "loading text: when nothing is loading it is empty and hidden");
        c.Check(!json.GetProperty("insideBar").GetBoolean() && json.GetProperty("barOpacity").GetDouble() == 0, "loading text: it is not part of the bar, and the bar is hidden");
        c.Check(json.GetProperty("display").GetString() != "none" && json.GetProperty("opacity").GetDouble() == 1, $"loading text: it is shown at {c.Size.Name} size while the bar is hidden");
        var left = json.GetProperty("left").GetDouble();
        var right = json.GetProperty("right").GetDouble();
        var viewerWidth = json.GetProperty("viewerWidth").GetDouble();
        c.Check(left >= 0 && right <= viewerWidth && json.GetProperty("bottom").GetDouble() <= json.GetProperty("viewerHeight").GetDouble()
            && Math.Abs(json.GetProperty("centerX").GetDouble() - (viewerWidth / 2)) <= 2,
            $"loading text: it is fully on the screen, at the bottom, in the middle ({left:0}..{right:0} of {viewerWidth:0} px)");
        await CloseViewerAsync(c);
    }

    // ----- Desktop: Ctrl + wheel, drag -----

    private static async Task WheelAsync(Ctx c, double x, double y, double deltaY, bool ctrl)
    {
        await c.Page.Mouse.MoveAsync((float)x, (float)y);
        if (ctrl)
        {
            await c.Page.Keyboard.DownAsync("Control");
        }

        await c.Page.Mouse.WheelAsync(0, (float)deltaY);
        if (ctrl)
        {
            await c.Page.Keyboard.UpAsync("Control");
        }

        await Task.Delay(60);
    }

    private static async Task WheelAndDragStepAsync(Ctx c, Item main, (double X, double Y) spot)
    {
        var rest = await ZoomAsync(c);
        c.Check(rest is { Scale: 1 }, "zoom: back at normal size before the wheel");
        var width = rest!.InnerWidth;

        // A plain wheel does nothing to the zoom.
        await WheelAsync(c, spot.X, spot.Y, -100, ctrl: false);
        c.Check((await ZoomAsync(c))?.Scale == 1, "zoom: a plain wheel (no Ctrl) does not zoom");

        // Ctrl + wheel up zooms in around the mouse.
        await WheelAsync(c, spot.X, spot.Y, -100, ctrl: true);
        var one = await ZoomAsync(c);
        c.Check(one is { IsZoomed: true } && one.Scale > 1.2 && one.Scale <= 1.55, $"zoom: one notch of Ctrl + wheel zooms in a little ({one?.Scale:0.00}x, at most 1.5x a notch)");
        c.Check(one is { VisualScale: 1 } && Math.Abs(one.InnerWidth - width) < 0.5, "zoom: the browser's own page zoom did not change (Ctrl + wheel is ours)");
        if (one?.Picture is not null && rest.Rest is { } box)
        {
            var pointX = (spot.X - box.Left) / box.Width;
            var pointY = (spot.Y - box.Top) / box.Height;
            var movedX = Math.Abs(one.Picture.Left + (pointX * one.Picture.Width) - spot.X);
            var movedY = Math.Abs(one.Picture.Top + (pointY * one.Picture.Height) - spot.Y);
            c.Check(movedX <= 1.5 || movedY <= 1.5, $"zoom: the point under the mouse stays under it ({movedX:0.0} px, {movedY:0.0} px off)");
        }

        for (var i = 0; i < 12; i++)
        {
            await WheelAsync(c, spot.X, spot.Y, -100, ctrl: true);
        }

        var most = await ZoomStillAsync(c);
        c.Check(most is { } && Math.Abs(most.Scale - 4) < 0.001, $"zoom: Ctrl + wheel stops at 4x ({most?.Scale:0.00}x after many notches)");
        c.Check(most?.NoGaps == true, "zoom: and the picture still leaves no black beyond its edges");
        await c.Run.ScreenshotAsync(c.Page, $"9-zoom-4x-{c.Size.Name}.png");

        // The sharp picture has been asked for once by now, however many notches there were.
        await WaitUntilAsync(async () => (await ZoomAsync(c))?.Sharp is { Loaded: true }, seconds: 15);
        c.Check(OriginalRequests(c, main) == 1 && (await ZoomAsync(c))?.Sharp is { Loaded: true }, $"zoom: the original of this photo was asked for once in all ({OriginalRequests(c, main)} request), and is loaded");

        // A mouse drag pans, and stops at the picture's edges. The mouse never swipes: the item stays.
        var idBefore = most!.Current;
        var tx = most.Tx;
        var ty = most.Ty;
        await WatchBarAsync(c);
        await DragAsync(c, spot.X, spot.Y, spot.X - 60, spot.Y - 40);
        var panned = await ZoomAsync(c);
        c.Check(panned is not null && (Math.Abs(panned.Tx - tx) > 20 || Math.Abs(panned.Ty - ty) > 20) && panned.Current == idBefore, $"zoom: a mouse drag pans the picture ({panned!.Tx - tx:0} px, {panned.Ty - ty:0} px) and does not change the item");
        c.Check((await BarAsync(c)).Log == "", "zoom: a drag is not a click (the bar did not change)");
        await DragAsync(c, spot.X, spot.Y, spot.X + 3000, spot.Y + 3000, steps: 20);
        var corner = await ZoomAsync(c);
        c.Check(corner?.NoGaps == true && corner.Picture is not null && corner.Stage is not null && Math.Abs(corner.Picture.Left - corner.Stage.Left) <= 1.5, "zoom: dragged far to one side, the picture stops with its edge on the screen's edge");
        await DragAsync(c, spot.X, spot.Y, spot.X - 3000, spot.Y - 3000, steps: 20);
        var other = await ZoomAsync(c);
        c.Check(other?.NoGaps == true && other.Picture is not null && other.Stage is not null && Math.Abs(other.Picture.Right - other.Stage.Right) <= 1.5, "zoom: and to the other side");

        // Ctrl + wheel down: back to normal size.
        for (var i = 0; i < 16; i++)
        {
            await WheelAsync(c, spot.X, spot.Y, 100, ctrl: true);
        }

        var normal = await ZoomStillAsync(c);
        c.Check(normal is { Zoomed: "", Scale: 1, Tx: 0, Ty: 0 }, "zoom: Ctrl + wheel down goes back to normal size");
    }

    private static async Task DragAsync(Ctx c, double fromX, double fromY, double toX, double toY, int steps = 8)
    {
        await c.Page.Mouse.MoveAsync((float)fromX, (float)fromY);
        await c.Page.Mouse.DownAsync();
        await c.Page.Mouse.MoveAsync((float)toX, (float)toY, new MouseMoveOptions { Steps = steps });
        await c.Page.Mouse.UpAsync();
        await Task.Delay(120);
    }

    // ----- Phone size: pinch, pan, spring back, swipe again -----

    private static async Task PinchStepAsync(Ctx c, List<Item> order, Item main, (double X, double Y) spot)
    {
        var rest = await ZoomAsync(c);
        if (rest?.Rest is null || rest.Stage is null)
        {
            return;
        }

        // 1. Two fingers apart: the zoom follows the distance, the point between the fingers stays under them while they are down.
        var cx = rest.Rest.CenterX;
        var cy = rest.Rest.CenterY;
        await PinchAsync(c, cx, cy, startGap: 100, endGap: 280);
        var during = await ZoomAsync(c);
        c.Check(during is { IsZoomed: true } && Math.Abs(during.Scale - 2.8) < 0.1, $"zoom: two fingers moving from 100 to 280 px apart zoom to about 2.8x ({during?.Scale:0.00}x)");
        if (during?.Picture is not null)
        {
            c.Check(Math.Abs(during.Picture.CenterX - cx) <= 2 && Math.Abs(during.Picture.CenterY - cy) <= 2,
                $"zoom: the middle of the picture, which was between the fingers, is still between them ({during.Picture.CenterX - cx:0.0} px, {during.Picture.CenterY - cy:0.0} px off)");
        }

        await LiftFingersAsync(c);
        var settled = await ZoomStillAsync(c);
        c.Check(settled is { IsZoomed: true } && Math.Abs(settled.Scale - 2.8) < 0.1 && settled.NoGaps, $"zoom: the fingers lift and the zoom stays ({settled?.Scale:0.00}x, no black beyond the edges)");
        await c.Run.ScreenshotAsync(c.Page, $"9-zoom-pinch-{c.Size.Name}.png");

        // 2. One finger pans: it does not change the item, and it is not a tap.
        var id = settled!.Current;
        await WatchBarAsync(c);
        await FingerDownAsync(c, spot.X, spot.Y);
        await FingerMoveAsync(c, spot.X, spot.X - 90, spot.Y, spot.Y - 50, steps: 8, stepMs: 25);
        var holding = await ZoomAsync(c);
        await FingerUpAsync(c);
        await Task.Delay(500);
        var panned = await ZoomAsync(c);
        c.Check(holding is not null && Math.Abs(holding.Tx - settled.Tx) + Math.Abs(holding.Ty - settled.Ty) > 20 && panned?.Current == id, $"zoom: one finger moves the zoomed picture ({holding!.Tx - settled.Tx:0} px, {holding.Ty - settled.Ty:0} px) and the item stays");
        c.Check(panned?.NoGaps == true && (await BarAsync(c)).Log == "", "zoom: it stops at the edges, and a pan is not a tap");
        await FingerDownAsync(c, spot.X, spot.Y);
        await FingerMoveAsync(c, spot.X, spot.X + 3000, spot.Y, spot.Y + 3000, steps: 12, stepMs: 20);
        await FingerUpAsync(c);
        await Task.Delay(300);
        c.Check((await ZoomAsync(c)) is { NoGaps: true, Picture: not null, Stage: not null } edge && Math.Abs(edge.Picture.Left - edge.Stage.Left) <= 1.5 && (await ZoomAsync(c))?.Current == id,
            "zoom: dragged a long way, the picture stops with its edge on the screen's edge, and still no swipe to the next item");

        // 3. Past the most: the zoom may go a little further while the fingers are down, then springs back to 4x.
        await PinchAsync(c, cx, cy, startGap: 100, endGap: 360);
        var over = await ZoomAsync(c);
        c.Check(over is not null && over.Scale > 4.05 && over.Scale <= 5.001, $"zoom: past 4x the picture stretches a little more while the fingers are down ({over?.Scale:0.00}x, at most 5x)");
        await LiftFingersAsync(c);
        var four = await ZoomStillAsync(c);
        c.Check(four is not null && Math.Abs(four.Scale - 4) < 0.001 && four.NoGaps, $"zoom: and springs back to 4x when they lift ({four?.Scale:0.00}x)");

        // 4. Fingers together: below normal size while they are down, back to normal size when they lift. Then the swipe works again.
        await PinchAsync(c, cx, cy, startGap: 360, endGap: 40);
        var under = await ZoomAsync(c);
        c.Check(under is not null && under.Scale < 1 && under.Scale >= 0.699, $"zoom: fingers pinched together go a little below normal size ({under?.Scale:0.00}x, at least 0.7x)");
        await LiftFingersAsync(c);
        var one = await ZoomStillAsync(c);
        c.Check(one is { Zoomed: "", Scale: 1, Tx: 0, Ty: 0 }, "zoom: back at normal size when they lift");

        var next = order.IndexOf(main) + 1 < order.Count ? order[order.IndexOf(main) + 1] : null;
        if (next is not null)
        {
            await SwipeAsync(c, c.Size.Width * 0.8, c.Size.Height * 0.5, c.Size.Width * 0.15, c.Size.Height * 0.5);
            c.Check(await WaitUntilAsync(async () => await ShownIdAsync(c) == next.Id, seconds: 5), "zoom: at normal size again, the swipe goes to the next item");
            await SwipeAsync(c, c.Size.Width * 0.15, c.Size.Height * 0.5, c.Size.Width * 0.8, c.Size.Height * 0.5);
            await WaitUntilAsync(async () => await ShownIdAsync(c) == main.Id, seconds: 5);
        }
    }

    // ----- The item changes, the window changes -----

    private static async Task ItemChangeAndResizeAsync(Ctx c, List<Item> order, Item main, (double X, double Y) spot)
    {
        await DoubleTapAsync(c, spot);
        var zoomed = await ZoomStillAsync(c);
        c.Check(zoomed is { IsZoomed: true }, "zoom: zoomed in again");
        var index = order.IndexOf(main);
        var targetIndex = index + 1 < order.Count ? index + 1 : index - 1;
        var target = order[targetIndex];

        // The arrow keys still change the item while zoomed, and the new item starts at normal size.
        await c.Page.Keyboard.PressAsync(targetIndex > index ? "ArrowRight" : "ArrowLeft");
        var moved = await WaitUntilAsync(async () => await ShownIdAsync(c) == target.Id, seconds: 8);
        var after = await ZoomAsync(c);
        c.Check(moved && after is { Zoomed: "", Scale: 1, Tx: 0, Ty: 0 }, "zoom: the arrow key goes to the next item, which starts at normal size");
        await c.Page.Keyboard.PressAsync(targetIndex > index ? "ArrowLeft" : "ArrowRight");
        await WaitUntilAsync(async () => await ShownIdAsync(c) == main.Id, seconds: 8);
        c.Check((await ZoomAsync(c)) is { Zoomed: "", Scale: 1 }, "zoom: and going back shows the first item at normal size too (the zoom is not remembered)");

        // A resize puts it back to normal size.
        await WaitPreviewAsync(c);
        await DoubleTapAsync(c, spot);
        await ZoomStillAsync(c);
        await c.Page.SetViewportSizeAsync(c.Size.Width, c.Size.Height - 60);
        await Task.Delay(400);
        c.Check((await ZoomAsync(c)) is { Zoomed: "", Scale: 1, Tx: 0, Ty: 0 }, "zoom: a new window size puts the picture back to normal size");
        await c.Page.SetViewportSizeAsync(c.Size.Width, c.Size.Height);
        await Task.Delay(300);
    }

    // ----- HEIC, a broken original, a video -----

    private static async Task HeicStepAsync(Ctx c, List<Item> order, (double X, double Y) spot)
    {
        var heic = order.FirstOrDefault(item => IsReadyPhoto(item) && item.Asset.MimeType is "image/heic" or "image/heif");
        if (heic is null)
        {
            c.Run.Skip($"[{c.Size.Name}] zoom: the dev library has no HEIC photo with a preview");
            return;
        }

        await CloseViewerAsync(c);
        if (!await OpenItemAsync(c, heic))
        {
            c.Run.Skip($"[{c.Size.Name}] zoom: the HEIC photo is not loaded in the grid");
            return;
        }

        var rest = await ZoomAsync(c);
        c.Check(rest is { HasLayer: true, Sharp: null }, "zoom: a HEIC photo has no sharp picture at all (the browser cannot draw HEIC)");
        await DoubleTapAsync(c, spot);
        var zoomed = await ZoomStillAsync(c);
        c.Check(zoomed is { IsZoomed: true, Failed: false } && zoomed.Scale > 1.9, $"zoom: it still zooms, on its preview ({zoomed?.Scale:0.00}x)");
        c.Check(OriginalRequests(c, heic) == 0, "zoom: and its original is never asked for");
        await CloseViewerAsync(c);
    }

    private static async Task BrokenOriginalStepAsync(Ctx c, List<Item> jpegs, Item main)
    {
        var other = jpegs.FirstOrDefault(item => item.Id != main.Id);
        if (other is null)
        {
            c.Run.Skip($"[{c.Size.Name}] zoom: only one JPEG photo in the dev library, no photo for the broken-original step");
            return;
        }

        var path = PathOf(other.Asset.Urls.Original);
        await c.Page.RouteAsync(url => PathOf(url) == path, route => route.AbortAsync());
        try
        {
            await CloseViewerAsync(c);
            if (!await OpenItemAsync(c, other))
            {
                c.Run.Skip($"[{c.Size.Name}] zoom: the photo for the broken-original step is not loaded in the grid");
                return;
            }

            var spot = PictureSpot(c);
            var rest = await ZoomAsync(c);
            await DoubleTapAsync(c, spot);
            // Zoom as far as it goes, so the sharp picture is surely asked for.
            if (c.Phone)
            {
                await PinchAsync(c, rest!.Rest!.CenterX, rest.Rest.CenterY, 100, 360);
                await LiftFingersAsync(c);
            }
            else
            {
                for (var i = 0; i < 8; i++)
                {
                    await WheelAsync(c, spot.X, spot.Y, -100, ctrl: true);
                }
            }

            await WaitUntilAsync(async () => (await ZoomAsync(c))?.Sharp is { Asked: not "" }, seconds: 10);
            await Task.Delay(800);
            var state = await ZoomAsync(c);
            c.Check(state?.Sharp is { Asked: not "", Loaded: false }, "zoom: when the original cannot be loaded it was asked for, and did not fade in");
            c.Check(state is { Failed: false } && state.PreviewW > 0, "zoom: the photo is NOT marked as failed: the preview stays");
            await c.Run.ScreenshotAsync(c.Page, $"9-zoom-broken-original-{c.Size.Name}.png");
        }
        finally
        {
            await c.Page.UnrouteAsync(url => PathOf(url) == path);
            await CloseViewerAsync(c);
        }
    }

    private static async Task VideoZoomStepAsync(Ctx c, List<Item> order, (double X, double Y) spot)
    {
        var video = order.FirstOrDefault(item => item.IsVideo);
        if (video is null)
        {
            c.Run.Skip($"[{c.Size.Name}] zoom: the dev library has no video");
            return;
        }

        // The video's own cell may not be in the grid; its photo neighbour is (as in the tap check): open that one, then move on to the video.
        var index = order.IndexOf(video);
        var neighbourIndex = index > 0 && IsReadyPhoto(order[index - 1]) ? index - 1 : index + 1 < order.Count && IsReadyPhoto(order[index + 1]) ? index + 1 : -1;
        if (neighbourIndex < 0 || !await OpenItemAsync(c, order[neighbourIndex]))
        {
            c.Run.Skip($"[{c.Size.Name}] zoom: the video, or the photo next to it, is not loaded in the grid");
            return;
        }

        if (!await MoveAsync(c, forward: index > neighbourIndex, byGesture: false, expectedId: video.Id))
        {
            c.Check(false, "zoom: could not move on to the video");
            return;
        }

        await c.Page.EvaluateAsync($"() => {{ const v = {VideoElementScript}; if (v) {{ v.muted = true; v.loop = true; }} }}");
        await Task.Delay(300);
        var state = await ZoomAsync(c);
        c.Check(state is { HasLayer: false, Zoomed: "" }, "zoom: a video has no zoom layer");
        var videoSpot = (spot.X, spot.Y - 80); // above the video's own bar
        await DoubleTapAsync(c, videoSpot);
        if (c.Phone)
        {
            await PinchAsync(c, c.Size.Width * 0.5, c.Size.Height * 0.45, 100, 300);
            await LiftFingersAsync(c);
        }
        else
        {
            await WheelAsync(c, videoSpot.Item1, videoSpot.Item2, -100, ctrl: true);
        }

        await Task.Delay(500);
        state = await ZoomAsync(c);
        c.Check(state is { Zoomed: "", HasLayer: false } && (await BarAsync(c)).Shown, $"zoom: a double {(c.Phone ? "tap" : "click")}{(c.Phone ? " and a pinch" : " and Ctrl + wheel")} on a video do nothing (it does not zoom; its bar stays)");
        // Chrome's own player goes fullscreen on a double click on a video (not ours): leave it, or the Close button is covered.
        await c.Page.EvaluateAsync("() => document.fullscreenElement ? document.exitFullscreen() : null");
        await Task.Delay(300);
        await c.Page.EvaluateAsync($"() => {{ const v = {VideoElementScript}; if (v) {{ v.pause(); }} }}");
        await CloseViewerAsync(c);
    }

    // "prefers-reduced-motion": the double tap zooms at once, with no animation.
    private static async Task ReducedMotionZoomAsync(Ctx c, Item main, (double X, double Y) spot)
    {
        await c.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.Reduce });
        try
        {
            if (!await OpenItemAsync(c, main))
            {
                return;
            }

            var rest = await ZoomAsync(c);
            var scales = new List<double>();
            var sampling = Task.Run(async () =>
            {
                for (var i = 0; i < 40; i++)
                {
                    await Task.Delay(20);
                    scales.Add((await ZoomAsync(c))?.Scale ?? 0);
                }
            });
            await DoubleTapAsync(c, spot);
            await sampling;
            var final = await ZoomStillAsync(c);
            var inBetween = scales.Count(scale => scale > 1.02 && final is not null && scale < final.Scale - 0.02);
            c.Check(final is { IsZoomed: true } && final.Transition.Split(',').All(part => part.Trim() == "0s") && inBetween == 0,
                $"zoom: with reduced motion the double {(c.Phone ? "tap" : "click")} zooms in one step ({inBetween} frames in between, transition {final?.Transition})");
            await CloseViewerAsync(c);
        }
        finally
        {
            await c.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.NoPreference });
        }
    }
}
