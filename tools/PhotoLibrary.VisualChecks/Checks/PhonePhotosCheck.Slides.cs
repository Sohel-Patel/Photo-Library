using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.3e, steps A6b to A6i of check 3.3 on the real phone: the picture follows a REAL finger (<c>adb shell input motionevent</c>
/// holds the finger on the screen while the page is looked at), slides on to the next item after a long swipe, springs back after a short
/// slow one, goes on after a quick flick (<c>adb shell input swipe</c>), only stretches at the first and the last item, does not move for a
/// move up, works with a video, and a real arrow key (<c>adb shell input keyevent</c>) still changes the item. The dev library is only read.
/// Not done on the phone (done by check 2.5 with a touch emulation): a second finger (adb cannot press two) and "prefers-reduced-motion".
/// </summary>
public sealed partial class PhonePhotosCheck
{
    private static bool IsReadyPhoto(LibraryItem item) =>
        !IsVideo(item.Asset) && item.Asset.ThumbStatus == "Ready" && item.Asset.Urls.Preview is not null && item.Asset.Urls.Small is not null;

    private static Task<string?> ShownIdAsync(PhoneDriver d) =>
        d.Page.EvaluateAsync<string?>("() => document.querySelector('[data-testid=viewer-stage]')?.dataset.asset ?? null");

    private static Task<double?> LeftOfAsync(PhoneDriver d, Guid id) => d.Page.EvaluateAsync<double?>(SlideProbe.LeftScript(id));

    private static async Task<IReadOnlyList<(int Slot, string Id, bool Loaded)>> SlidesOfThePageAsync(PhoneDriver d) =>
        SlideProbe.ParseSlides(await d.Page.EvaluateAsync<string>(SlideProbe.SlidesScript));

    private static Task<bool> WaitShownAsync(PhoneDriver d, Guid id, int seconds = 12) =>
        d.WaitConditionAsync($"document.querySelector('[data-testid=viewer-stage]')?.dataset.asset === '{id:D}'", TimeSpan.FromSeconds(seconds));

    /// <summary>
    /// Judges a slide or a spring-back (task 3.Re). What it DOES is judged on every device: it ends on its rest place and never moves away from
    /// it. How many frames were drawn is a speed question: judged on a real phone, only printed on an emulator (like the 1 second zoom limit).
    /// </summary>
    private static void CheckMotion(CheckRun run, PhoneDriver d, SlideProbe.Motion motion, string what, string detail)
    {
        run.Check(motion.EndsAtRest(), $"{what}: it ends on its rest place and never moves away from it ({detail})");
        var frames = $"{what}: {motion.Between} frames in between (from {motion.Start:0.#} px)";
        if (Emulator.IsFrameCountJudged(d.Adb.Serial))
        {
            run.Check(motion.FramesEnough(), $"{frames}, at least 3 are needed");
        }
        else
        {
            run.Note($"{frames}. NOT judged: {d.Adb.Serial} is an emulator (the frame count is only judged on real phones)");
        }
    }

    // Lifts the real finger while the page writes down where a slide is in every frame (the first frames are the held place).
    private static async Task<SlideProbe.Motion> LiftAndSampleAsync(PhoneDriver d, Guid slideOf, double cssX, double cssY, int milliseconds = 1600)
    {
        var sampling = d.Page.EvaluateAsync<double[]>(SlideProbe.SampleScript(slideOf, milliseconds));
        await Task.Delay(60, d.Token);
        await d.FingerAsync("UP", cssX, cssY);
        return SlideProbe.Analyse(await sampling);
    }

    private static async Task ViewerSlidesAsync(World w, LibraryItem firstJuly)
    {
        var run = w.Run;
        var d = w.Driver;
        var flat = w.Library.Flat;

        // Four photos in a row (before, shown, next, one more), the shown one in or just after July 2025.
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
            run.Skip("A6b. The dev library has no run of 4 photos with previews: the slide steps are skipped");
            return;
        }

        var before = flat[start - 1];
        var shown = flat[start];
        var after = flat[start + 1];
        var next = flat[start + 2];
        var size = await d.Page.EvaluateAsync<double[]>("() => [innerWidth, innerHeight]");
        double width = size[0];
        double y = size[1] * 0.5; // the picture, away from the buttons at the top and the control bar of a video at the bottom
        var fingerDown = false;

        try
        {
            // A6b. The neighbours are on the page, with their pictures loaded, BEFORE the finger moves.
            Assert(await OpenItemAsync(d, shown.Asset), "A6b. The viewer opens on the first photo of the run");
            var ready = await d.WaitConditionAsync(
                $"(() => {{ const s = ({SlideProbe.SlidesScript.Trim()})(); return s.split('|').length === 3 && !s.includes(':false') && s.includes('-1:{before.Asset.Id:D}') && s.includes('1:{after.Asset.Id:D}'); }})()",
                TimeSpan.FromSeconds(30));
            run.Check(ready, "A6b. The item before, the shown item and the item after are all on the page with their pictures loaded (nothing slides in empty)");

            // A6c. A real finger goes down and moves 30% of the width to the left and STAYS: the picture follows it.
            await d.FingerAsync("DOWN", width * 0.8, y);
            fingerDown = true;
            await d.FingerAsync("MOVE", width * 0.5, y);
            await Task.Delay(400, d.Token);
            var offset = -width * 0.3;
            var shownLeft = await LeftOfAsync(d, shown.Asset.Id);
            var afterLeft = await LeftOfAsync(d, after.Asset.Id);
            var beforeLeft = await LeftOfAsync(d, before.Asset.Id);
            run.Check(shownLeft is { } s && Math.Abs(s - offset) <= 8, $"A6c. While the real finger is down, the shown picture follows it ({shownLeft:0.#} px, the finger moved {offset:0.#} px)");
            run.Check(afterLeft is { } a && Math.Abs(a - (width + offset)) <= 8, $"A6c. The next picture comes in beside it ({afterLeft:0.#} px)");
            run.Check(beforeLeft is { } b && Math.Abs(b - (-width + offset)) <= 8, $"A6c. The previous picture waits on the other side ({beforeLeft:0.#} px)");
            run.Check((await SlidesOfThePageAsync(d)).All(slide => slide.Loaded), "A6c. No slide is empty while the finger holds the picture");
            run.Check(await ShownIdAsync(d) == shown.Asset.Id.ToString("D"), "A6c. The item does not change while the finger is still down");
            await d.ShotAsync("A6c-finger-dragging");

            // A6d. The finger lifts after a third of the width: the picture slides on to the next item, in several frames.
            var motion = await LiftAndSampleAsync(d, after.Asset.Id, width * 0.5, y);
            fingerDown = false;
            CheckMotion(run, d, motion, "A6d. After the long swipe the next picture slides in", $"from {motion.Start:0} px, ends at {motion.End:0.#} px");
            run.Check(await WaitShownAsync(d, after.Asset.Id), "A6d. After the slide the next item is shown");
            run.Check(await LeftOfAsync(d, after.Asset.Id) is { } rest && Math.Abs(rest) <= 1, "A6d. And it lies exactly at the rest place");

            // A6e. A short, slow swipe (60 px, the finger rests) springs back.
            await d.FingerAsync("DOWN", width * 0.6, y);
            fingerDown = true;
            await d.FingerAsync("MOVE", (width * 0.6) - 60, y);
            await Task.Delay(500, d.Token);
            var held = await LeftOfAsync(d, after.Asset.Id);
            run.Check(held is { } h && Math.Abs(h - -60) <= 8, $"A6e. A short move drags the picture too ({held:0.#} px)");
            motion = await LiftAndSampleAsync(d, after.Asset.Id, (width * 0.6) - 60, y);
            fingerDown = false;
            CheckMotion(run, d, motion, "A6e. After a short slow swipe the picture springs back", $"ends at {motion.End:0.#} px");
            await Task.Delay(400, d.Token);
            run.Check(await ShownIdAsync(d) == after.Asset.Id.ToString("D"), "A6e. A short slow swipe does not change the item");

            // A6f. A short but quick flick (adb input swipe, 90 ms) goes on.
            await d.SwipeAsync(width * 0.7, y, (width * 0.7) - 75, y, 90);
            run.Check(await WaitShownAsync(d, next.Asset.Id, 6), "A6f. A short, quick flick (75 px in 90 ms) goes to the next item");
            await d.ShotAsync("A6f-flicked");

            // A6g. A move up (a little sideways) does not drag the picture sideways, does not scroll the page behind and does not change the item.
            var scrollY = await d.ScrollYAsync();
            await d.FingerAsync("DOWN", width * 0.5, size[1] * 0.8);
            fingerDown = true;
            await d.FingerAsync("MOVE", width * 0.55, size[1] * 0.3);
            await Task.Delay(300, d.Token);
            var verticalLeft = await LeftOfAsync(d, next.Asset.Id);
            await d.FingerAsync("UP", width * 0.55, size[1] * 0.3);
            fingerDown = false;
            await Task.Delay(500, d.Token);
            run.Check(verticalLeft is { } v && Math.Abs(v) <= 1 && await ShownIdAsync(d) == next.Asset.Id.ToString("D") && await d.ScrollYAsync() == scrollY,
                $"A6g. A move up does not drag the picture sideways, does not change the item and the page behind does not scroll ({verticalLeft:0.#} px)");

            // A6h. A real arrow key (a keyboard connected to the phone) still changes the item, and so does the left one back.
            await d.PressKeyAsync(PhoneInput.DpadLeftKeyCode);
            var keyBack = await WaitShownAsync(d, after.Asset.Id, 6);
            await d.PressKeyAsync(PhoneInput.DpadRightKeyCode);
            var keyForward = await WaitShownAsync(d, next.Asset.Id, 6);
            run.Check(keyBack && keyForward, $"A6h. A real Left and Right arrow key (adb keyevent) still change the item (left: {keyBack}, right: {keyForward})");
            await CloseViewerButtonAsync(d);

            // A6i. First and last item: the picture only stretches a little and springs back.
            await EdgeAsync(w, flat[0], towardsNothingIsRight: true, "A6i. First item", width, y);
            await EdgeAsync(w, flat[^1], towardsNothingIsRight: false, "A6i. Last item", width, y);

            // A6j. A video.
            await VideoSlidesAsync(w, width, y);
        }
        finally
        {
            if (fingerDown)
            {
                await d.FingerAsync("UP", width * 0.5, y); // never leave a finger on the screen
            }

            await CloseViewerButtonAsync(d);
        }
    }

    // A failed step of the set-up (the viewer did not open) is a failed check, not a crash.
    private static void Assert(bool ok, string step)
    {
        if (!ok)
        {
            throw new VisualCheckException(step);
        }
    }

    // The newest or the oldest item: a finger that pulls towards the side where nothing is moves the picture a little (with resistance).
    private static async Task EdgeAsync(World w, LibraryItem item, bool towardsNothingIsRight, string what, double width, double y)
    {
        var run = w.Run;
        var d = w.Driver;
        var fingerDown = false;
        if (!await OpenItemAsync(d, item.Asset))
        {
            run.Check(false, $"{what}: the viewer opened on it");
            return;
        }

        try
        {
            var from = towardsNothingIsRight ? width * 0.2 : width * 0.8;
            var to = towardsNothingIsRight ? width * 0.6 : width * 0.4;
            await d.FingerAsync("DOWN", from, y);
            fingerDown = true;
            await d.FingerAsync("MOVE", to, y);
            await Task.Delay(400, d.Token);
            var left = await LeftOfAsync(d, item.Asset.Id);
            var moved = Math.Abs(to - from);
            var slides = await SlidesOfThePageAsync(d);
            var missingSlot = towardsNothingIsRight ? -1 : 1;
            run.Check(left is { } l && Math.Sign(l) == (towardsNothingIsRight ? 1 : -1) && Math.Abs(l) > 15 && Math.Abs(l) < moved * 0.75,
                $"{what}: the picture stretches a little ({left:0.#} px) but less than the finger ({moved:0.#} px)");
            run.Check(slides.All(slide => slide.Slot != missingSlot), $"{what}: there is no picture on that side to slide in");
            await d.ShotAsync(towardsNothingIsRight ? "A6i-first-item-stretched" : "A6i-last-item-stretched");
            var motion = await LiftAndSampleAsync(d, item.Asset.Id, to, y);
            fingerDown = false;
            CheckMotion(run, d, motion, $"{what}: after the finger lifts it springs back", $"ends at {motion.End:0.#} px");
            await Task.Delay(300, d.Token);
            run.Check(await ShownIdAsync(d) == item.Asset.Id.ToString("D"), $"{what}: the item did not change");

            // A quick flick past the end does nothing either.
            await d.SwipeAsync(from, y, from + (Math.Sign(to - from) * 90), y, 90);
            await Task.Delay(900, d.Token);
            run.Check(await ShownIdAsync(d) == item.Asset.Id.ToString("D") && await LeftOfAsync(d, item.Asset.Id) is { } rest && Math.Abs(rest) <= 1,
                $"{what}: a quick flick past the end does nothing");
        }
        finally
        {
            if (fingerDown)
            {
                await d.FingerAsync("UP", width * 0.5, y);
            }

            await CloseViewerButtonAsync(d);
        }
    }

    // A video: next to a photo it is only a picture (no player, no big file), a swipe slides onto it, it plays while the picture is dragged,
    // and it still jumps afterwards. A finger on its control bar does not drag the picture.
    private static async Task VideoSlidesAsync(World w, double width, double y)
    {
        var run = w.Run;
        var d = w.Driver;
        var flat = w.Library.Flat;
        var video = flat.FirstOrDefault(item => IsVideo(item.Asset));
        if (video is null)
        {
            run.Skip("A6j. The dev library has no video");
            return;
        }

        var neighbour = video.FlatIndex > 0 && IsReadyPhoto(flat[video.FlatIndex - 1]) ? flat[video.FlatIndex - 1]
            : video.FlatIndex + 1 < flat.Count && IsReadyPhoto(flat[video.FlatIndex + 1]) ? flat[video.FlatIndex + 1] : null;
        if (neighbour is null)
        {
            run.Skip("A6j. The first video has no photo next to it");
            return;
        }

        var videoIsNext = video.FlatIndex > neighbour.FlatIndex;
        var fingerDown = false;
        try
        {
            run.Check(await OpenItemAsync(d, neighbour.Asset), "A6j. The viewer opens on the photo next to the video");
            var poster = await d.WaitConditionAsync(
                $"(() => {{ const s = ({SlideProbe.SlidesScript.Trim()})(); return s.includes('{video.Asset.Id:D}:true'); }})()", TimeSpan.FromSeconds(30));
            run.Check(poster, "A6j. The video next to the shown photo is a slide with its poster");
            run.Check(await d.Page.EvaluateAsync<int>("() => document.querySelectorAll('video').length") == 0,
                "A6j. A neighbour video is only a picture: no video player (no big file) is on the page");

            await d.SwipeAsync(width * (videoIsNext ? 0.8 : 0.2), y, width * (videoIsNext ? 0.2 : 0.8), y, 250);
            run.Check(await WaitShownAsync(d, video.Asset.Id, 15), "A6j. A real swipe slides onto the video");
            run.Check(await d.WaitConditionAsync("(() => { const v = document.querySelector('[data-testid=viewer-video]'); return !!v && v.readyState >= 1 && isFinite(v.duration); })()", TimeSpan.FromSeconds(40)),
                "A6j. The video loads its length");

            // The dev library's first video is only 3 seconds long: it loops, so "still playing" stays true while the check works.
            await d.Page.EvaluateAsync("async () => { const v = document.querySelector('[data-testid=viewer-video]'); v.muted = true; v.loop = true; await v.play(); }");
            run.Check(await d.WaitConditionAsync("document.querySelector('[data-testid=viewer-video]').currentTime > 0.5", TimeSpan.FromSeconds(30)), "A6j. The video plays");

            // The picture of the playing video follows the finger and the video keeps playing.
            await d.FingerAsync("DOWN", width * 0.75, y);
            fingerDown = true;
            await d.FingerAsync("MOVE", width * 0.55, y);
            await Task.Delay(400, d.Token);
            var left = await LeftOfAsync(d, video.Asset.Id);
            var playing = await d.Page.EvaluateAsync<bool>("() => !document.querySelector('[data-testid=viewer-video]').paused");
            run.Check(left is { } l && Math.Abs(l - (-width * 0.2)) <= 8, $"A6j. A playing video's picture follows the finger ({left:0.#} px)");
            run.Check(playing, "A6j. The video keeps playing while it is dragged");
            await d.ShotAsync("A6j-video-dragging");
            var motion = await LiftAndSampleAsync(d, video.Asset.Id, width * 0.55, y);
            fingerDown = false;
            CheckMotion(run, d, motion, "A6j. A short drag on a playing video springs back", $"ends at {motion.End:0.#} px");
            await Task.Delay(400, d.Token);
            run.Check(await ShownIdAsync(d) == video.Asset.Id.ToString("D") && await d.Page.EvaluateAsync<bool>("() => !document.querySelector('[data-testid=viewer-video]').paused"),
                "A6j. The video is still shown and playing");

            // It still jumps.
            var jump = await d.Page.EvaluateAsync<double[]>(
                "() => new Promise(done => { const v = document.querySelector('[data-testid=viewer-video]'); const target = v.duration / 2; v.addEventListener('seeked', () => done([target, v.currentTime]), { once: true }); v.currentTime = target; })");
            run.Check(Math.Abs(jump[1] - jump[0]) < 2, $"A6j. The video still jumps to the middle ({jump[1]:0.0} s)");

            // A finger on the control bar belongs to the video: the picture does not move.
            var bottom = await d.Page.EvaluateAsync<double>("() => document.querySelector('[data-testid=viewer-video]').getBoundingClientRect().bottom");
            await d.FingerAsync("DOWN", width * 0.7, bottom - 28);
            fingerDown = true;
            await d.FingerAsync("MOVE", width * 0.4, bottom - 28);
            await Task.Delay(300, d.Token);
            var barLeft = await LeftOfAsync(d, video.Asset.Id);
            await d.FingerAsync("UP", width * 0.4, bottom - 28);
            fingerDown = false;
            await Task.Delay(400, d.Token);
            run.Check(barLeft is { } bl && Math.Abs(bl) <= 1 && await ShownIdAsync(d) == video.Asset.Id.ToString("D"), $"A6j. A finger on the video's control bar does not drag the picture ({barLeft:0.#} px)");
            await d.Page.EvaluateAsync("() => document.querySelector('[data-testid=viewer-video]').pause()");
        }
        finally
        {
            if (fingerDown)
            {
                await d.FingerAsync("UP", width * 0.5, y);
            }

            await CloseViewerButtonAsync(d);
        }
    }
}
