using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 5.1g, Part B of check 5.1: selecting many photos in the Android app with a REAL finger (<c>adb shell input motionevent</c> keeps it on the screen while
/// the page is looked at), real taps and the real Back key. Its own small library (the same made-up photos as Part A, at most 80 may be selected),
/// reached over the USB cable through a <see cref="LinkProxy"/> that can make the answers late: so the page meets parts that are not loaded yet.
/// Only the second finger is not a real one: adb has one finger, so two touch points are sent through the WebView's debug link (as in check 3.3, Plan B).
/// At the end the phone is put back: saved settings deleted, no reverse link, stay-awake and Do Not Disturb as before.
/// </summary>
public sealed partial class SelectPhotosCheck
{
    private const int PhoneLimit = 80;

    private Adb _adb = null!;
    private PhoneApp _app = null!;
    private PhoneDriver _d = null!;
    private LinkProxy _link = null!;

    // What the page itself saw: events that must not come, and in every frame of a drag where the page and the next unloaded part were.
    private const string WatchScript =
        """
        () => {
            const log = window.plPhone = { clicks: 0, cancelled: 0, dragged: 0, menus: 0, frames: [] };
            document.addEventListener('click', () => log.clicks++, true);
            document.addEventListener('touchcancel', () => log.cancelled++, true);
            document.addEventListener('dragstart', () => log.dragged++, true);
            window.addEventListener('contextmenu', event => { if (!event.defaultPrevented) log.menus++; });
            window.plSample = () => {
                log.frames = [];
                log.sampling = true;
                const frame = time => {
                    const top = document.querySelector('.selection-bar')?.getBoundingClientRect().bottom ?? 0;
                    const bottom = document.querySelector('.bottom-bar').getBoundingClientRect().top;
                    const gap = [...document.querySelectorAll('.month-placeholder, [data-rest]')].map(e => e.getBoundingClientRect()).find(b => b.bottom > top);
                    log.frames.push([time, scrollY, gap ? gap.top - bottom : 9999]);
                    if (log.sampling) requestAnimationFrame(frame);
                };
                requestAnimationFrame(frame);
            };
        }
        """;

    private sealed record Frame(double Time, double Scroll, double GapBelowTheScreen);

    private void B(bool ok, string step) => _run.Check(ok, $"[phone] {step}");

    private async Task PartBAsync(CancellationToken cancellationToken)
    {
        var run = _run;
        _size = "phone app";
        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        _adb = await Adb.ConnectAsync(Environment.GetEnvironmentVariable("ANDROID_HOME"), run.Device, cancellationToken);
        _app = new PhoneApp(_adb);
        B(true, $"One phone is connected ({_adb.Serial})");
        await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, cancellationToken);
        _d = new PhoneDriver(run, _adb, _app, _member, cancellationToken);

        var copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck51);
        CopyServer? server = null;
        string? oldStayAwake = null, oldDnd = null;
        _link = new LinkProxy(LinkProxy.FindFreePort());
        try
        {
            server = await CopyServer.StartAsync(repoRoot, copy,
                ["--AssetPageSize", $"{PageSize}", "--MaxAssetsPerChange", $"{PhoneLimit}", "--Auth:AccessTokenMinutes", "120", "--Auth:LoginAttemptsPerMinute", "1000"], cancellationToken);
            _server = server.Address;
            using var http = new HttpClient { BaseAddress = server.Address };

            // The app is built and installed while the photos are uploaded.
            var install = PhoneApp.InstallAsync(repoRoot, _adb, cancellationToken);
            await FillAsync(http, copy);
            var (installed, tail) = await install;
            B(installed, "The app builds and installs on the phone (dotnet build -t:Install)");
            if (!installed)
            {
                run.Note(tail);
                return;
            }

            _link.Target = server.Address.Port;
            _link.Start();
            await _d.LinkAsync(_link.Port, _link.Port);

            oldStayAwake = await _app.StayAwakeSettingAsync(cancellationToken);
            await _app.KeepScreenOnWhilePluggedInAsync(cancellationToken);
            oldDnd = await _app.DoNotDisturbModeAsync(cancellationToken);
            await _app.BlockNotificationsAsync(cancellationToken);
            await PhoneAppCheck.WakeAndCheckUnlockedAsync(run, _adb, cancellationToken);
            try
            {
                await PhoneFlowAsync();
            }
            catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException)
            {
                B(false, $"The check could not go on: {ex.Message.Split('\n')[0]}");
                if (_d.HasPage)
                {
                    await _d.ShotAsync("stopped");
                }
            }
        }
        finally
        {
            await PutPhoneBackAsync(oldStayAwake, oldDnd);
            await _link.DisposeAsync();
            if (server is not null)
            {
                await server.DisposeAsync();
                B(server.ProcessGone && server.PortFree && server.FolderDeleted, "The check's server is stopped and its temp folder is deleted");
            }
            else
            {
                copy.Delete();
            }
        }

        foreach (var problem in _d.ConsoleProblems.Distinct())
        {
            run.Note($"console: {problem}");
        }

        B(_d.ConsoleProblems.Count == 0, "No console errors in the app's page");
    }

    private async Task PhoneFlowAsync()
    {
        var d = _d;
        await d.StopAndClearAsync();
        await d.StartAppAsync();
        B(await d.WaitAsync("connect-title"), "1 a first start shows Connect");
        await d.TypeAsync("[data-testid=server-address]", $"127.0.0.1:{_link.Port}");
        await d.TapAsync("[data-testid=connect-button]");
        B(await d.WaitAsync("server-name"), "1 Connect leads to Login");
        await d.LogInAsync();
        var inApp = await d.WaitAsync("tab-photos", 30);
        await d.CloseOtherWindowAsync("1");
        B(inApp, "1 Login opens Photos");
        await d.Page.EvaluateAsync(WatchScript);

        var dec = await IdsAsync(Dec);
        var nov = await IdsAsync(Nov);
        List<Guid> all = [.. dec, .. nov, .. await IdsAsync(Oct), .. await IdsAsync(Sep)];
        B(await d.WaitConditionAsync($"document.querySelector('[data-asset=\"{dec[0]:D}\"] img')?.naturalWidth > 0", TimeSpan.FromSeconds(30)), "1 the photos are there");
        await d.WaitAsync("select-button");
        var button = await BoxAsync("[data-testid=select-button]");
        var title = await BoxAsync(".tab-title");
        B(button.Width >= 43.9 && button.Height >= 43.9 && button.Right <= button.Page && button.Top >= 6 && button.Top < title.Bottom,
            $"1 the Select button stands beside the title, not against the status bar ({button.Width:0} x {button.Height:0}, {button.Top:0} px from the top)");
        await d.ShotAsync("1-photos");

        // ---- 2: a normal swipe and a normal tap are as before ----
        var middle = button.Page / 2;
        await d.SwipeAsync(middle, 560, middle, 260, 250);
        await Task.Delay(1200, _token);
        B(await d.ScrollYAsync() > 150, $"2 a normal swipe scrolls the page ({await d.ScrollYAsync():0} px)");
        B(!await d.ExistsAsync("selection-bar"), "2 and selects nothing");
        await ScrollToTopAsync();
        await TapPhotoAsync(dec[1]);
        B(await d.WaitAsync("viewer"), "2 a normal tap opens the photo");
        await d.BackAsync();
        B(!await d.ExistsAsync("viewer"), "2 Back closes it");

        // ---- 3: the long press ----
        await ResetLogAsync();
        var since = await PhoneClockAsync();
        await DownAsync(dec[2]);
        await PhoneCountAsync(1, "3 a long press selects the photo while the finger is still down");
        await d.ShotAsync("3-long-press");
        await LiftAsync();
        await Task.Delay(500, _token);
        await PhoneCountAsync(1, "3 the finger goes up: it stays selected (no click takes it out)");
        await MarkedAsync([dec[2]], "3 that photo has its marks");
        B(!await d.ExistsAsync("viewer"), "3 the photo did not open");
        await VibrationsAsync(since, "3");
        var log = await LogAsync();
        B(log is { Clicks: 0, Cancelled: 0, Dragged: 0, Menus: 0 }, $"3 the page got no click, the finger was not taken away, no picture was dragged, no menu ({log})");
        await SizesAsync();
        await TalkBackNodesAsync();
        var bar = await BoxAsync("[data-testid=selection-bar]");
        var check = await BoxAsync($"[data-month='{Dec}'] .month-check");
        B(check.Top >= bar.Bottom, $"3 at the top of the page the bar does not cover the checkbox of the first month ({check.Top - bar.Bottom:0.0} px below it)");

        // ---- 4: tap adds and removes; Back ends the selection and nothing else ----
        await TapPhotoAsync(dec[4]);
        await PhoneCountAsync(2, "4 a tap adds a photo");
        await TapPhotoAsync(dec[4]);
        await PhoneCountAsync(1, "4 a second tap takes it out");
        await d.BackAsync();
        B(!await d.ExistsAsync("selection-bar"), "4 the Back key ends the selection");
        B(await _app.IsInFrontAsync(_token) && await d.ExistsAsync("timeline"), "4 the app is still in front, on Photos");
        await MarkedAsync([], "4 no photo keeps a mark");

        // ---- 5: drag: the range grows and shrinks, the page stays still ----
        await DownAsync(dec[7]); // selected before the drag
        await LiftAsync();
        await ResetLogAsync();
        var place = await d.ScrollYAsync();
        await DownAsync(dec[1]);
        await MoveToAsync(dec[5]);
        await PhoneCountAsync(6, "5 the finger moves on to the sixth photo: five in a row, and the one from before");
        await MarkedAsync([.. dec.Skip(1).Take(5), dec[7]], "5 exactly these");
        await d.ShotAsync("5-range");
        await MoveToAsync(nov[1]);
        await PhoneCountAsync(9, "5 on into November");
        await MoveToAsync(dec[2]);
        await PhoneCountAsync(3, "5 the finger goes back: the range gets smaller, the one from before stays");
        var header = await BoxAsync($"[data-month='{Nov}'] .month-header");
        await FingerAsync("MOVE", header.Page - 20, header.Top + (header.Height / 2));
        await PhoneWaitAsync("Number(document.querySelector('[data-testid=selection-count]').textContent.split(' ')[0]) >= 8", "5 on a month title the nearest photo counts");
        B(Math.Abs(await d.ScrollYAsync() - place) < 1, "5 the page did not scroll under the finger");
        B(await d.Page.EvaluateAsync<bool>("() => document.querySelector('[data-testid=selection-count-read]').textContent === '1 selected'"), "5 a screen reader is not told every step");
        await LiftAsync();
        await PhoneWaitAsync("document.querySelector('[data-testid=selection-count-read]').textContent === document.querySelector('[data-testid=selection-count]').textContent", "5 only the count at the end");
        log = await LogAsync();
        B(log is { Clicks: 0, Cancelled: 0, Dragged: 0, Menus: 0 }, $"5 no click, no picture dragged, no menu ({log})");
        await d.BackAsync();

        // ---- 5b: the photo where the drag starts decides: a selected one takes the range out (the owner's change after task 5.1) ----
        await DownAsync(dec[1]);
        await MoveToAsync(dec[6]);
        await LiftAsync();
        await PhoneCountAsync(6, "5b a first drag selects six");
        await DownAsync(dec[3]); // selected
        await PhoneCountAsync(5, "5b a long press on a selected photo takes it out");
        await MoveToAsync(dec[5]);
        await PhoneCountAsync(3, "5b dragging on takes the range out; the photos before it stay");
        await MoveToAsync(dec[4]);
        await PhoneCountAsync(4, "5b back and forth in one drag: the photo the finger left is selected again");
        await LiftAsync();
        await PhoneCountAsync(4, "5b the finger goes up: it stays so");
        await MarkedAsync([dec[1], dec[2], dec[5], dec[6]], "5b exactly these keep their marks");
        await DownAsync(dec[1]); // selected
        await MoveToAsync(dec[6]);
        await PhoneCountAsync(0, "5b a drag over all of them: \"0 selected\" while the finger is down");
        await LiftAsync();
        B(await d.WaitConditionAsync("!document.querySelector('[data-testid=selection-bar]')", TimeSpan.FromSeconds(8)), "5b the last one taken out: selection mode ends when the finger goes up");
        await MarkedAsync([], "5b no photo keeps a mark");

        await EdgesAsync(all);
        await DeleteAndUndoAsync(dec, nov);
        await InterruptedAsync(dec);
    }

    // What Android gives to a screen reader (TalkBack reads exactly these): one photo is selected, the bar is there.
    private async Task TalkBackNodesAsync()
    {
        var xml = await _adb.RunAsync(["exec-out", "uiautomator", "dump", "/dev/tty"], _token);
        await File.WriteAllTextAsync(Path.Combine(_run.OutputFolder, "phone-screen-reader.xml"), xml, _token);
        var nodes = ScreenNodes.Parse(xml);
        foreach (var name in new[] { "Cancel", "Delete", "Select" })
        {
            B(nodes.Any(n => n is { Clickable: true, Enabled: true } && n.Spoken == name), $"3 for TalkBack: a button \"{name}\"");
        }

        B(nodes.Any(n => n.Clickable && n.Spoken == "Select all of December 2025"), "3 for TalkBack: the month title says \"Select all of December 2025\"");
        // On or off is not in this dump, for no element of a WebView (tried with a plain checked <input>): the marks in the page are looked at above.
        var boxes = nodes.Where(n => n.Clickable && n.Class.EndsWith("CheckBox", StringComparison.Ordinal)).ToList();
        var photos = boxes.Where(n => n.Spoken.StartsWith("Photo, ", StringComparison.Ordinal)).ToList();
        B(photos.Count > 8 && boxes.All(n => n.Spoken.Length > 0), $"3 for TalkBack: every photo is a checkbox with a name ({photos.Count} photos, for example \"{photos.FirstOrDefault()?.Spoken}\")");
        B(nodes.Count(n => n.Spoken == "1 selected") == 1, "3 for TalkBack: \"1 selected\" is there once, not twice");
    }

    // ---- 6: hold the finger at the edge ----
    private async Task EdgesAsync(List<Guid> all)
    {
        var d = _d;
        await ScrollToTopAsync();
        await Task.Delay(1500, _token); // the months near the screen are loaded
        _link.ResponseDelayMs = 2500;   // from here on new pages come late
        var bar = await BoxAsync(".bottom-bar");
        var x = bar.Page / 2;
        await ResetLogAsync();
        await DownAsync(all[0]);
        await d.Page.EvaluateAsync("() => window.plSample()");
        await FingerAsync("MOVE", x, bar.Top - 52); // just inside the zone
        await Task.Delay(700, _token);
        var slow = await StopSamplingAsync();
        await d.Page.EvaluateAsync("() => window.plSample()");
        await FingerAsync("MOVE", x, bar.Top - 3);
        var note = await d.WaitConditionAsync("document.querySelector('[data-testid=selection-note]').textContent.startsWith('You can select up to')", TimeSpan.FromSeconds(60));
        var fast = await StopSamplingAsync();
        await d.ShotAsync("6-limit");
        _link.ResponseDelayMs = 0;

        B(SpeedOf(slow) > 30, $"6 near the bottom edge the page scrolls by itself ({SpeedOf(slow):0} px per second just inside the zone)");
        B(SpeedOf(fast) > 2 * SpeedOf(slow), $"6 and faster next to the bar ({SpeedOf(fast):0} px per second)");
        var into = fast.Zip(fast.Skip(1)).Where(pair => pair.Second.Scroll > pair.First.Scroll + 0.5).Select(pair => pair.Second.GapBelowTheScreen).DefaultIfEmpty(9999).Min();
        B(into >= -2, $"6 it never scrolled on into a part with no photos ({into:0.0} px)");
        var waited = fast.Zip(fast.Skip(1)).Where(pair => Math.Abs(pair.Second.Scroll - pair.First.Scroll) < 0.1 && Math.Abs(pair.Second.GapBelowTheScreen) < 3).Sum(pair => pair.Second.Time - pair.First.Time);
        B(waited > 300, $"6 it waited there until the photos had arrived ({waited:0} ms in all)");
        B(note, $"6 at {PhoneLimit} the range stops growing and the bar says why");
        await PhoneCountAsync(PhoneLimit, "6 the finger did not move: the range grew while the page scrolled");
        await MarkedAsync([.. all.Take(PhoneLimit)], "6 exactly the first ones of the grid");
        var steps = fast.Zip(fast.Skip(1)).Select(pair => pair.Second.Time - pair.First.Time).Order().ToList();
        _run.Note($"[phone] 6 {steps.Count} frames, the middle one took {steps[steps.Count / 2]:0} ms, the slowest {steps[^1]:0} ms (Debug build: not judged)");

        var top = await BoxAsync("[data-testid=selection-bar]");
        await FingerAsync("MOVE", x, top.Bottom + 3);
        B(await d.WaitConditionAsync("scrollY < 1", TimeSpan.FromSeconds(20)), "6 near the top edge it scrolls back to the top");
        await PhoneWaitAsync("Number(document.querySelector('[data-testid=selection-count]').textContent.split(' ')[0]) < 12", "6 and the range got small again");
        B(await d.Page.EvaluateAsync<bool>("() => !document.querySelector('[data-testid=selection-note]').textContent.trim()"), "6 the sentence about the limit is gone");
        await LiftAsync();
        await d.BackAsync();
        B(!await d.ExistsAsync("selection-bar"), "6 Back ends the selection");

        // ---- 6b: a drag that starts on a SELECTED photo takes out, also while the page scrolls by itself (the owner's change after task 5.1) ----
        await ScrollToTopAsync();
        await Task.Delay(1500, _token);
        bar = await BoxAsync(".bottom-bar");
        await DownAsync(all[0]);
        await FingerAsync("MOVE", x, bar.Top - 3);
        await d.WaitConditionAsync("document.querySelector('[data-testid=selection-note]').textContent.startsWith('You can select up to')", TimeSpan.FromSeconds(60));
        await LiftAsync();
        await PhoneCountAsync(PhoneLimit, "6b first drag: the first ones of the grid up to the limit");
        await ScrollToTopAsync();
        await DownAsync(all[0]); // selected: this drag takes out
        await PhoneCountAsync(PhoneLimit - 1, "6b a long press on a selected photo takes it out");
        await FingerAsync("MOVE", x, bar.Top - 3);
        var allOut = await d.WaitConditionAsync("document.querySelector('[data-testid=selection-count]').textContent === '0 selected'", TimeSpan.FromSeconds(60));
        B(allOut && await d.ScrollYAsync() > 0, "6b at the bottom edge the page scrolls by itself and the range goes OUT (\"0 selected\")");
        await d.ShotAsync("6b-deselect-at-the-edge");
        var top2 = await BoxAsync("[data-testid=selection-bar]");
        await FingerAsync("MOVE", x, top2.Bottom + 3);
        B(await d.WaitConditionAsync("scrollY < 1", TimeSpan.FromSeconds(20)), "6b near the top edge it scrolls back to the top");
        await PhoneWaitAsync($"Number(document.querySelector('[data-testid=selection-count]').textContent.split(' ')[0]) > {PhoneLimit - 12}", "6b what the finger left is selected again");
        await LiftAsync();
        B(await d.ExistsAsync("selection-bar"), "6b photos are still selected: selection mode stays");
        await d.BackAsync();
        B(!await d.ExistsAsync("selection-bar"), "6b Back ends the selection");
    }

    // ---- 7: more than 50: the question, Back, Delete, Undo ----
    private async Task DeleteAndUndoAsync(List<Guid> dec, List<Guid> nov)
    {
        var d = _d;
        await ScrollToTopAsync();
        await d.TapAsync("[data-testid=select-button]");
        await PhoneCountAsync(0, "7 the Select button starts with nothing selected");
        await d.TapAsync($"[data-month='{Nov}'] [data-testid=month-select]");
        await PhoneCountAsync(60, "7 a tap on the title of November selects the month");
        await d.TapAsync("[data-testid=selection-delete]");
        B(await d.WaitAsync("confirm-dialog"), "7 more than 50: the app asks first");
        await d.ShotAsync("7-question");
        await d.BackAsync();
        B(!await d.ExistsAsync("confirm-dialog"), "7 Back answers the question first");
        await PhoneCountAsync(60, "7 the selection is still there");
        await d.TapAsync("[data-testid=selection-delete]");
        await d.WaitAsync("confirm-dialog");
        await d.TapAsync("[data-testid=confirm-ok]");
        await PhoneMessageAsync("60 items moved to Trash", "7 Delete");
        var message = await BoxAsync("[data-testid=undo-message]");
        var bar = await BoxAsync(".bottom-bar");
        var undo = await BoxAsync("[data-testid=undo-button]");
        B(message.Bottom <= bar.Top && undo.Width >= 43.9 && undo.Height >= 43.9, $"7 the message stands above the bottom bar ({bar.Top - message.Bottom:0} px), Undo is big enough ({undo.Width:0} x {undo.Height:0})");
        await d.ShotAsync("7-undo");
        B((await IdsAsync(Nov)).Count == 0, "7 the server has no photo of November any more");
        await d.TapAsync("[data-testid=undo-button]");
        await PhoneMessageAsync("60 items are back.", "7 a tap on Undo");
        B((await IdsAsync(Nov)).SequenceEqual(nov), "7 the server has all of November again");

        // The server is off: the selection stays.
        await DownAsync(dec[0]);
        await MoveToAsync(dec[2]);
        await LiftAsync();
        await PhoneCountAsync(3, "8 three photos are selected");
        _link.Cut();
        await d.TapAsync("[data-testid=selection-delete]");
        await PhoneWaitAsync("document.querySelector('[data-testid=selection-note]').textContent.startsWith('The items could not be moved')", "8 the server is off: a calm sentence");
        await PhoneCountAsync(3, "8 and the selection stays");
        _link.Restore();
        await d.TapAsync("[data-testid=selection-delete]");
        await PhoneMessageAsync("3 items moved to Trash", "8 the server is back: Delete works");
        await d.TapAsync("[data-testid=undo-button]");
        await PhoneMessageAsync("3 items are back.", "8 Undo");
    }

    // ---- 9: things that end a drag ----
    private async Task InterruptedAsync(List<Guid> dec)
    {
        var d = _d;
        await ScrollToTopAsync();
        var cdp = await d.Page.Context.NewCDPSessionAsync(d.Page);
        async Task Fingers(string type, params Guid[] on)
        {
            var points = new List<object>();
            foreach (var id in on)
            {
                var box = await PhotoBoxAsync(id);
                points.Add(new { x = box.Left + (box.Width / 2), y = box.Top + (box.Height / 2), id = points.Count });
            }

            await cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object> { ["type"] = type, ["touchPoints"] = points });
        }

        await Fingers("touchStart", dec[0]);
        await Task.Delay(900, _token);
        await Fingers("touchMove", dec[2]);
        await PhoneCountAsync(3, "9 (touch points sent to the page) a drag over three photos");
        await Fingers("touchStart", dec[2], dec[6]);
        await Fingers("touchMove", dec[5], dec[6]);
        await Task.Delay(300, _token);
        await PhoneCountAsync(3, "9 a second finger ends the drag: the range stays as it was");
        await Fingers("touchEnd");
        await cdp.DetachAsync();
        await Task.Delay(300, _token);
        await PhoneCountAsync(3, "9 also after both fingers are up");
        await TapPhotoAsync(dec[4]);
        await PhoneCountAsync(4, "9 the next tap works as always");
        await d.BackAsync();

        // Another app comes to the front in the middle of a drag, like a phone call.
        await DownAsync(dec[0]);
        await MoveToAsync(dec[3]);
        await PhoneCountAsync(4, "9 a real finger drags over four photos");
        await _app.PressHomeAsync(_token);
        await Task.Delay(1000, _token);
        await LiftAsync();
        await _app.OpenFromLauncherAsync(_token);
        await Task.Delay(1500, _token);
        await PhoneCountAsync(4, "9 another app was in front meanwhile: the range is still selected");
        await d.SwipeAsync(180, 560, 180, 260, 250);
        await Task.Delay(1200, _token);
        B(await d.ScrollYAsync() > 150, "9 and a normal swipe scrolls the page again");
        await PhoneCountAsync(4, "9 it selects nothing");

        await d.OpenTabAsync("settings");
        await d.OpenTabAsync("photos");
        await d.WaitConditionAsync("document.querySelector('[data-asset]') !== null");
        B(!await d.ExistsAsync("selection-bar"), "10 after another tab nothing is selected any more");
        await d.BackAsync(1200);
        B(!await _app.IsInFrontAsync(_token), "10 Back on Photos leaves the app, as always (no old selection takes the key)");
        await _app.OpenFromLauncherAsync(_token);
        await Task.Delay(1000, _token);
    }

    // ================================================================ helpers ================================================================

    private double _fingerX, _fingerY;

    private async Task FingerAsync(string action, double x, double y)
    {
        (_fingerX, _fingerY) = (x, y);
        await _d.FingerAsync(action, x, y);
    }

    // The finger goes down on a photo and stays: longer than the long press takes.
    private async Task DownAsync(Guid id)
    {
        var box = await PhotoBoxAsync(id);
        await FingerAsync("DOWN", box.Left + (box.Width / 2), box.Top + (box.Height / 2));
        await Task.Delay(800, _token);
    }

    private async Task MoveToAsync(Guid id)
    {
        var box = await PhotoBoxAsync(id);
        await FingerAsync("MOVE", box.Left + (box.Width / 2), box.Top + (box.Height / 2));
    }

    private Task LiftAsync() => FingerAsync("UP", _fingerX, _fingerY);

    private Task TapPhotoAsync(Guid id) => _d.TapAsync($"[data-asset='{id:D}']");

    private async Task ScrollToTopAsync()
    {
        await _d.Page.EvaluateAsync("() => window.scrollTo({ top: 0, behavior: 'instant' })");
        await Task.Delay(500, _token);
    }

    private sealed record Box(double Left, double Top, double Width, double Height, double Page)
    {
        public double Right => Left + Width;

        public double Bottom => Top + Height;
    }

    private Task<Box> PhotoBoxAsync(Guid id) => BoxAsync($"[data-asset='{id:D}']");

    private async Task<Box> BoxAsync(string selector)
    {
        var n = await _d.Page.EvalOnSelectorAsync<double[]>(selector, "e => { const b = e.getBoundingClientRect(); return [b.left, b.top, b.width, b.height, innerWidth]; }");
        return new Box(n[0], n[1], n[2], n[3], n[4]);
    }

    private async Task PhoneWaitAsync(string condition, string step) => B(await _d.WaitConditionAsync(condition, TimeSpan.FromSeconds(8)), step);

    private async Task PhoneCountAsync(int count, string step)
    {
        var ok = await _d.WaitConditionAsync($"document.querySelector('[data-testid=selection-count]')?.textContent === '{count} selected'", TimeSpan.FromSeconds(8));
        B(ok, $"{step}: \"{count} selected\"{(ok ? "" : $" (found: {(await _d.ExistsAsync("selection-count") ? await _d.TextAsync("selection-count") : "no bar")})")}");
    }

    private async Task PhoneMessageAsync(string text, string step)
    {
        var ok = await _d.WaitConditionAsync($"document.querySelector('[data-testid=undo-text]')?.textContent === '{text}'", TimeSpan.FromSeconds(10));
        B(ok, $"{step}: \"{text}\"");
    }

    private async Task MarkedAsync(IReadOnlyCollection<Guid> ids, string step)
    {
        await Task.Delay(100, _token);
        var marks = await _d.Page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('[data-asset].selected[role=checkbox][aria-checked=\"true\"]')].map(c => c.dataset.asset)");
        var loaded = (await _d.Page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('[data-asset]')].map(c => c.dataset.asset)")).ToHashSet();
        var wanted = ids.Select(id => id.ToString("D")).Where(loaded.Contains).ToHashSet();
        B(wanted.SetEquals(marks), $"{step} ({marks.Length} marked, {wanted.Count} expected)");
    }

    private async Task SizesAsync()
    {
        foreach (var testId in new[] { "selection-cancel", "selection-delete" })
        {
            var box = await BoxAsync($"[data-testid={testId}]");
            B(box.Width >= 43.9 && box.Height >= 43.9 && box.Left >= 0 && box.Right <= box.Page && box.Top >= 0, $"3 {testId} is on the screen and big enough ({box.Width:0} x {box.Height:0})");
        }
    }

    private sealed record PageLog(int Clicks, int Cancelled, int Dragged, int Menus);

    private Task ResetLogAsync() => _d.Page.EvaluateAsync("() => Object.assign(window.plPhone, { clicks: 0, cancelled: 0, dragged: 0, menus: 0 })");

    private async Task<PageLog> LogAsync()
    {
        var n = await _d.Page.EvaluateAsync<int[]>("() => { const l = window.plPhone; return [l.clicks, l.cancelled, l.dragged, l.menus]; }");
        return new PageLog(n[0], n[1], n[2], n[3]);
    }

    private async Task<List<Frame>> StopSamplingAsync()
    {
        var frames = await _d.Page.EvaluateAsync<double[][]>("() => { window.plPhone.sampling = false; return window.plPhone.frames; }");
        return [.. frames.Select(f => new Frame(f[0], f[1], f[2]))];
    }

    // The fastest quarter of a second, so waiting for photos does not count.
    private static double SpeedOf(List<Frame> frames)
    {
        var best = 0.0;
        var from = 0;
        for (var to = 0; to < frames.Count; to++)
        {
            while (frames[to].Time - frames[from].Time > 250)
            {
                var seconds = (frames[to].Time - frames[from].Time) / 1000;
                best = Math.Max(best, (frames[to].Scroll - frames[from].Scroll) / seconds);
                from++;
            }
        }

        return best;
    }

    private async Task<string> PhoneClockAsync() => (await _adb.RunAsync(["shell", "date", "+%m-%d_%H:%M:%S"], _token)).Trim().Replace('_', ' ') + ".000";

    /// <summary>How many vibrations Android has written down since this moment ("12-28 09:16:01.420"), from <c>dumpsys vibrator_manager</c>.</summary>
    public static int VibrationsSince(string dumpsys, string since) =>
        VibrationStart().Matches(dumpsys).Count(match => IsAtOrAfter(match.Groups[1].Value, since));

    /// <summary>
    /// Android writes no year, so "12-31" is not "after" "01-02": of two moments more than half a year apart, the one with the bigger month is the
    /// year before.
    /// </summary>
    private static bool IsAtOrAfter(string moment, string since)
    {
        static DateTime Read(string text) => DateTime.ParseExact("2024-" + text, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture); // a leap year
        var later = Read(moment) - Read(since);
        if (later > TimeSpan.FromDays(183))
        {
            later -= TimeSpan.FromDays(366);
        }
        else if (later < TimeSpan.FromDays(-183))
        {
            later += TimeSpan.FromDays(366);
        }

        return later >= TimeSpan.Zero;
    }

    [GeneratedRegex(@"startTime: (\d\d-\d\d \d\d:\d\d:\d\d\.\d{3})")]
    private static partial Regex VibrationStart();

    private async Task VibrationsAsync(string since, string step)
    {
        if (Emulator.IsEmulator(_adb.Serial))
        {
            _run.Note($"[phone] {step} the vibration is NOT judged: {_adb.Serial} is an emulator");
            return;
        }

        var count = VibrationsSince(await _adb.RunAsync(["shell", "dumpsys", "vibrator_manager"], _token), since);
        B(count == 1, string.Create(CultureInfo.InvariantCulture, $"{step} the phone vibrated once at the long press ({count})"));
    }

    private async Task PutPhoneBackAsync(string? oldStayAwake, string? oldDnd)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await TryPhoneAsync(async () =>
        {
            await _d.CloseViewAsync();
            await _d.StopAndClearAsync();
            B(true, "The phone is clean again: the app's saved server address and login are deleted");
        });
        foreach (var port in _d.Links.ToList())
        {
            await TryPhoneAsync(() => _d.UnlinkAsync(port));
        }

        B(_d.Links.Count == 0, "No link between the phone and this computer is left");
        if (oldDnd is not null)
        {
            await TryPhoneAsync(() => _app.RestoreDoNotDisturbAsync(oldDnd, limit.Token));
        }

        if (oldStayAwake is not null)
        {
            await TryPhoneAsync(() => _app.RestoreStayAwakeAsync(oldStayAwake, limit.Token));
            _run.Note("[phone] Do Not Disturb and \"stay awake\" are put back");
        }
    }

    private async Task TryPhoneAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or IOException or OperationCanceledException or InvalidOperationException or TimeoutException)
        {
            B(false, $"clean-up step failed: {ex.Message.Split('\n')[0]}");
        }
    }
}
