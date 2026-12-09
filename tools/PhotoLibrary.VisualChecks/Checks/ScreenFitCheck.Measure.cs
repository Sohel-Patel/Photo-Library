using Microsoft.Playwright;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

// The measuring half of check 3.R: one call per screen takes the picture, reads the page's boxes and the phone's bars, and applies R1 to R7.
public sealed partial class ScreenFitCheck
{
    // The titles that are MEANT to end in "..." when they are long (decision of the plan): the viewer title.
    private static readonly string[] EllipsisAllowed = ["viewer-date"];

    private string _profileName = "";
    private int _step;

    /// <summary>The folder of the current pretend phone: <c>3.R\&lt;device&gt;\&lt;P#&gt;\</c>.</summary>
    private string ProfileFolder => Path.Combine(_run.OutputFolder, _deviceName, _profileName);

    private void StartProfile(string profileName)
    {
        _profileName = profileName;
        _step = 0;
        Directory.CreateDirectory(ProfileFolder);
    }

    private string NextShotName(string screen) => $"{++_step:D2}-{screen}.png";

    /// <summary>Records that the check could not get to a screen (a tap did nothing, the page did not load). That is a finding too.</summary>
    private void CouldNotReach(string screen, string why)
    {
        _run.Note($"{_profileName}: could not reach \"{screen}\": {why}");
        _report.Add(_deviceName, _profileName, screen,
            [new LayoutProblem("R0", $"The check could not reach the screen \"{screen}\"", why)], null);
    }

    /// <summary>Runs one step that gets to a screen; any failure becomes a finding and the next steps still run.</summary>
    private async Task<bool> ReachAsync(string screen, Func<Task<bool>> action)
    {
        try
        {
            bool reached;
            try
            {
                reached = await action();
            }
            catch (WebViewNotOnScreenException)
            {
                // Another app's "isn't responding" box may hide the app: when it was there it is closed now, and the step is tried once more.
                if (!await PressWaitOnNotRespondingAsync())
                {
                    throw;
                }

                reached = await action();
            }

            if (reached)
            {
                return true;
            }

            CouldNotReach(screen, "the page did not show what was expected within the wait time");
        }
        catch (Exception ex) when (ex is VisualCheckException or PlaywrightException or TimeoutException)
        {
            CouldNotReach(screen, ex.Message.Split('\n')[0]);
        }

        return false;
    }

    /// <summary>
    /// True when our app is the window in front and fills the whole display. Otherwise it waits (the launcher may still be settling after a
    /// switch) and looks again, up to 6 times. When it stays wrong, the screen is NOT measured: one finding "The app is not in front" with what
    /// Android says, and the picture, replaces every colour finding. See <see cref="AppInFront"/>.
    /// </summary>
    private async Task<bool> AppIsInFrontAsync(string screen, string relative)
    {
        AppFront front;
        for (var attempt = 1; ; attempt++)
        {
            front = AppInFront.Read(await _adb.RunAsync(["shell", "dumpsys", "window"], _token), await _adb.RunAsync(["shell", "dumpsys", "window", "windows"], _token), PhoneApp.PackageId);
            if (front.Ok)
            {
                return true;
            }

            if (attempt >= 6)
            {
                break;
            }

            _run.Note(F($"{_profileName} / {screen}: the app is not in front yet ({front.Detail}); waiting ({attempt} of 5)"));
            await Task.Delay(1500, _token);
            await PressWaitOnNotRespondingAsync();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_run.OutputFolder, relative))!);
        await File.WriteAllBytesAsync(Path.Combine(_run.OutputFolder, relative), await _adb.ScreenshotAsync(_token), _token);
        _report.Measured(_deviceName, _profileName, screen);
        _report.Add(_deviceName, _profileName, screen,
            [new LayoutProblem("R0", "The app is not in front", $"{(front.InFront ? "the app has the focus but does not fill the display" : "another window has the focus")}: {front.Detail}. The screen was not measured (the colours on it are not the app's)")],
            relative);
        _run.Note(F($"{_profileName} / {screen}: the app is not in front: {front.Detail}"));
        return false;
    }

    /// <summary>
    /// When ANOTHER app's "isn't responding" box is in front (the emulator's home screen after a navigation switch), presses its "Wait" button
    /// (never "Close app") and waits until our app is in front again. True when it did that. See <see cref="SystemDialogs"/>.
    /// </summary>
    private async Task<bool> PressWaitOnNotRespondingAsync()
    {
        var pressed = false;
        for (var i = 0; i < 3; i++)
        {
            var package = SystemDialogs.NotRespondingPackage(await _adb.RunAsync(["shell", "dumpsys", "window"], _token));
            if (package is null || package == PhoneApp.PackageId)
            {
                return pressed;
            }

            var wait = SystemDialogs.WaitButton(await _adb.RunAsync(["exec-out", "uiautomator", "dump", "/dev/tty"], _token));
            if (wait is not { } point)
            {
                return pressed;
            }

            _run.Note($"{_profileName}: \"{package} isn't responding\" was in front of the app: pressed Wait");
            await _adb.RunAsync(["shell", "input", "tap", point.X.ToString(System.Globalization.CultureInfo.InvariantCulture), point.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)], _token);
            await Task.Delay(2000, _token);
            pressed = true;
        }

        return pressed;
    }

    /// <summary>
    /// Takes the whole-screen picture, reads the page and the bars, and applies the rules. <paramref name="keyboard"/>: the soft keyboard is
    /// open; the fields and the submit button must be above it (R6) after the page is scrolled to its end.
    /// </summary>
    private PageProbe? _lastProbe;

    /// <summary>Measures a screen at the top; when the page scrolls, scrolls to the end and measures that too (the bottom bar must not hide the last item).</summary>
    private async Task MeasureWithEndAsync(string screen)
    {
        _lastProbe = null;
        await MeasureAsync(screen);
        if (_lastProbe is { MaxScrollY: > 1 })
        {
            await PageProbeScript.ScrollToEndAsync(_d.Page, 250);
            await MeasureAsync(screen + "-end");
            await PageProbeScript.ScrollToTopAsync(_d.Page);
        }
    }

    private async Task MeasureAsync(string screen, bool keyboard = false)
    {
        await Task.Delay(700, _token);
        await PressWaitOnNotRespondingAsync(); // another app's "isn't responding" box must not be measured as our screen
        var shotName = NextShotName(screen);
        var relative = Path.Combine(_deviceName, _profileName, shotName);

        // Our app must be the window in front and fill the display. If the launcher (its bar, its dock) shows instead, wait and look again; if it stays,
        // say so: the colours of that screen are the launcher's, not the app's, and must not be reported as colour problems (task 3.Re).
        if (!await AppIsInFrontAsync(screen, relative))
        {
            return;
        }

        // With the keyboard open the page is measured AS ANDROID LEFT IT (task 3.Rc-1): the focused field must be in sight without any help.
        // The button of the form is judged later, after a scroll to the end (what a person would do). Before 3.Rc-1 the check scrolled first,
        // which could move the focused field out of sight and hide the problem.
        PageProbe? probe = null;
        try
        {
            probe = await PageProbeScript.MeasureAsync(_d.Page);
            _lastProbe = probe;
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException or System.Text.Json.JsonException)
        {
            _report.Add(_deviceName, _profileName, screen, [new LayoutProblem("R0", "The page could not be measured", ex.Message.Split('\n')[0])], null);
        }

        var dump = await _adb.RunAsync(["shell", "dumpsys", "window"], _token);
        var status = ScreenInsets.StatusBar(dump);
        var navigation = ScreenInsets.NavigationBar(dump);
        var cutouts = ScreenInsets.Cutouts(dump);
        var keyboardFrame = keyboard ? ScreenInsets.Keyboard(dump) : null;
        var webView = PhoneScreen.WebViewPlace(await _adb.RunAsync(["exec-out", "uiautomator", "dump", "/dev/tty"], _token));
        var png = await _adb.ScreenshotAsync(_token);
        // A screen that is black from edge to edge although our window is in front: the app has not drawn (or the emulator's drawing failed). Look again a few
        // times; if it stays black this is ONE finding, not thirty colour findings. The photo viewer is black on purpose and is not asked.
        for (var again = 0; probe is not { ViewerOpen: true } && AppInFront.IsBlank(PixelGrid.FromPng(png)) && again < 5; again++)
        {
            _run.Note(F($"{_profileName} / {screen}: the screen is all black although the app is in front; looking again ({again + 1} of 5)"));
            await Task.Delay(2000, _token);
            png = await _adb.ScreenshotAsync(_token);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_run.OutputFolder, relative))!);
        await File.WriteAllBytesAsync(Path.Combine(_run.OutputFolder, relative), png, _token);
        _report.Measured(_deviceName, _profileName, screen);
        if (probe is not { ViewerOpen: true } && AppInFront.IsBlank(PixelGrid.FromPng(png)))
        {
            _report.Add(_deviceName, _profileName, screen,
                [new LayoutProblem("R0", "The app is not in front", "the app's window has the focus, but the whole screen is black: nothing is drawn (the app has not drawn its page, or the emulator's drawing failed). The screen was not measured")],
                relative);
            return;
        }

        if (probe is null)
        {
            return;
        }

        var problems = new List<LayoutProblem>();
        problems.AddRange(LayoutRules.OffScreen(probe));
        problems.AddRange(LayoutRules.CutOff(probe, EllipsisAllowed));
        problems.AddRange(LayoutRules.Overlaps(probe));
        problems.AddRange(LayoutRules.LastItemAboveBar(probe));
        problems.AddRange(LayoutRules.DialogFits(probe));
        var (tooSmall, warnings) = LayoutRules.TooSmall(probe);
        problems.AddRange(tooSmall);
        _report.Add(_deviceName, _profileName, screen, warnings, relative, warning: true);

        // ---- R4: the bars and the top space ----
        if (status is null)
        {
            problems.Add(new LayoutProblem("R4", "The status bar could not be read from the phone", "dumpsys window has no readable status bar line (the safe area was not checked on this screen)"));
        }

        if (webView is null)
        {
            problems.Add(new LayoutProblem("R4", "The app's WebView is not on the screen", "uiautomator does not list it (a window of another app is in front?)"));
        }
        else
        {
            problems.AddRange(LayoutRules.UnderBars(probe, webView, probe.PixelRatio, status, navigation, cutouts));
            problems.AddRange(LayoutRules.ExtraTopSpace(probe, webView.Top, status?.Bottom, probe.PixelRatio));
        }

        // ---- R5: the colours behind the bars, from the picture ----
        var grid = PixelGrid.FromPng(png);
        // A question over the viewer (Move to trash?) is on a black screen too: the viewer is open behind it.
        var expected = probe.ViewerOpen ? ((byte)0, (byte)0, (byte)0) : CssColor.Parse(probe.BodyBackground) ?? ((byte)255, (byte)255, (byte)255);
        var expectedName = probe.ViewerOpen ? "black" : $"the page colour rgb({expected.Item1}, {expected.Item2}, {expected.Item3})";
        if (status is not null)
        {
            problems.AddRange(EdgeColors.Judge(EdgeColors.Read(grid, status), expected, expectedName, "the status bar", MinIconPixels(status)));
        }

        // With the keyboard open, the strip behind the navigation bar is the keyboard's own colour: not the app's to judge.
        if (navigation is not null && !keyboard)
        {
            var reading = EdgeColors.Read(grid, navigation);
            var judged = EdgeColors.Judge(reading, expected, expectedName, "the navigation bar", Math.Min(20, MinIconPixels(navigation)));
            // The app's own bottom bar is white; a white strip under it is fine on the pages.
            if (!probe.ViewerOpen && reading.R > 235 && reading.G > 235 && reading.B > 235)
            {
                judged = judged.Where(p => !p.Title.Contains("is not", StringComparison.Ordinal)).ToList();
            }

            // The icons of the navigation bar belong to the phone: faint ones are a warning, not a failure (see EdgeColors.SplitPhoneControlled).
            var (failures, phoneControlled) = EdgeColors.SplitPhoneControlled(judged, reading, Math.Min(20, MinIconPixels(navigation)));
            problems.AddRange(failures);
            if (phoneControlled.Count > 0)
            {
                _run.Note(F($"{_profileName} / {screen}: the navigation bar icons have faint contrast (phone-controlled, a warning, not a failure)"));
                _report.Add(_deviceName, _profileName, screen, phoneControlled, relative, warning: true);
            }
        }

        // The bands BESIDE the page (on its side the frame keeps room for the camera): the page colour too (task 3.Rc-1). Only the colour:
        // there are no icons in them.
        if (webView is not null && !keyboard)
        {
            foreach (var (name, band) in EdgeColors.SideBands(webView, grid.Width, navigation))
            {
                problems.AddRange(EdgeColors.Judge(EdgeColors.Read(grid, band), expected, expectedName, name, minIconPixels: 0)
                    .Select(problem => problem with { Title = problem.Title.Replace($"The strip behind {name}", $"The colour of {name}", StringComparison.Ordinal) }));
            }
        }

        // ---- R6: the keyboard ----
        if (keyboard)
        {
            if (keyboardFrame is null || webView is null)
            {
                // No docked keyboard in the window dump: either it did not open, or it FLOATS (ColorOS shows Gboard as a small floating
                // window when the phone is on its side). That is not the app's fault and cannot be judged: a note, not a problem.
                _report.Add(_deviceName, _profileName, screen,
                    [new LayoutProblem("R6", $"The keyboard rule was not judged on {screen}", "dumpsys window shows no docked keyboard (it did not open, or it floats over the page): look at the screenshot")],
                    relative, warning: true);
            }
            else
            {
                _run.Note(F($"{_profileName} / {screen}: keyboard at {keyboardFrame.Top}-{keyboardFrame.Bottom} px, the page at {webView.Top}-{webView.Bottom} px"));
                // 1. The field you type in, as the page is now.
                problems.AddRange(LayoutRules.FocusedFieldVisible(probe, webView, keyboardFrame, screen));

                // 2. Its button, after a scroll to the end (a second picture shows that state).
                await PageProbeScript.ScrollToEndAsync(_d.Page, 250);
                var atEnd = await PageProbeScript.MeasureAsync(_d.Page);
                var endProblems = LayoutRules.SubmitReachable(atEnd, webView, keyboardFrame, screen);
                var endShot = Path.Combine(_deviceName, _profileName, NextShotName(screen + "-end"));
                await File.WriteAllBytesAsync(Path.Combine(_run.OutputFolder, endShot), await _adb.ScreenshotAsync(_token), _token);
                _report.Add(_deviceName, _profileName, screen + "-end", endProblems, endShot);
            }
        }

        _report.Add(_deviceName, _profileName, screen, problems, relative);
        if (problems.Count > 0)
        {
            _run.Note($"{_profileName} / {screen}: {problems.Count} problem(s)");
        }
    }

    private static int MinIconPixels(ScreenRect strip) =>
        Math.Max(20, (strip.Right - strip.Left) * (strip.Bottom - strip.Top) / 1500);

    /// <summary>
    /// The pretend phone is what it says, before anything is measured (task 3.Rc-1): the page stands the right way (on its side = wider than
    /// high), and its width in CSS pixels is the screen's width minus the room Android's frame keeps on the sides for the camera or a
    /// navigation bar (within 2.5 dp). False = the screen is not the pretend phone: nothing more is measured on it (it is a finding).
    /// </summary>
    private async Task<bool> CheckPretendPhoneAsync(PretendPhone profile)
    {
        var probe = await PageProbeScript.MeasureAsync(_d.Page);
        var width = probe.ViewportWidth;
        var height = probe.ViewportHeight;
        _run.Note($"{_profileName}: the page is {width:0} x {height:0} CSS px at pixel ratio {probe.PixelRatio:0.00}, text size {probe.HtmlFontPx:0.#} px");
        _report.Note($"{_deviceName} {_profileName}: page {width:0} x {height:0} CSS px, pixel ratio {probe.PixelRatio:0.00}, html font {probe.HtmlFontPx:0.#} px");

        var sideways = width > height;
        var wayUpOk = sideways == profile.Landscape;
        _run.Check(wayUpOk, $"{_profileName} stands the right way: the page is {(sideways ? "wider than high (on its side)" : "higher than wide (upright)")}, {(profile.Landscape ? "on its side" : "upright")} expected");
        if (!wayUpOk)
        {
            CouldNotReach("the right way up", $"the page is {width:0} x {height:0} dp: the screen did not stay {(profile.Landscape ? "on its side" : "upright")}; this pretend phone is not measured");
            return false;
        }

        if (profile is { Width: { } pixelsAcross, Height: { } pixelsDown, Density: { } density })
        {
            var screenWidth = profile.Landscape ? pixelsDown : pixelsAcross;
            var dump = await _adb.RunAsync(["shell", "dumpsys", "window"], _token);
            var room = ScreenInsets.SideRoom(dump, screenWidth);
            var expected = LayoutRules.ExpectedPageWidth(screenWidth, density, room);
            var ok = Math.Abs(width - expected) <= 2.5;
            var why = room.Left + room.Right > 0
                ? F($" = {screenWidth} px minus {room.Left} px on the left and {room.Right} px on the right that the frame keeps for the camera or the navigation bar, at {density / 160.0:0.##} px per dp")
                : "";
            _run.Check(ok, F($"{_profileName} is the pretend phone it should be: the page is {width:0.#} dp wide ({expected:0.#} expected{why})"));
            if (!ok)
            {
                CouldNotReach("the pretend phone's size", F($"the page is {width:0.#} dp wide, {expected:0.#} expected: this pretend phone is not measured"));
                return false;
            }
        }

        return true;
    }
}
