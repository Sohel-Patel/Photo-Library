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
            if (await action())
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
        var shotName = NextShotName(screen);
        var relative = Path.Combine(_deviceName, _profileName, shotName);

        if (keyboard)
        {
            // The page may need to scroll to show the button: do what a person would do.
            await PageProbeScript.ScrollToEndAsync(_d.Page, 250);
        }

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
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_run.OutputFolder, relative))!);
        await File.WriteAllBytesAsync(Path.Combine(_run.OutputFolder, relative), png, _token);
        _report.Measured(_deviceName, _profileName, screen);

        if (probe is null)
        {
            return;
        }

        var problems = new List<LayoutProblem>();
        problems.AddRange(LayoutRules.OffScreen(probe));
        problems.AddRange(LayoutRules.CutOff(probe, EllipsisAllowed));
        problems.AddRange(LayoutRules.Overlaps(probe));
        problems.AddRange(LayoutRules.LastItemAboveBar(probe));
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
        var expected = probe.Layer == "viewer" ? ((byte)0, (byte)0, (byte)0) : CssColor.Parse(probe.BodyBackground) ?? ((byte)255, (byte)255, (byte)255);
        var expectedName = probe.Layer == "viewer" ? "black" : $"the page colour rgb({expected.Item1}, {expected.Item2}, {expected.Item3})";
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
            if (probe.Layer != "viewer" && reading.R > 235 && reading.G > 235 && reading.B > 235)
            {
                judged = judged.Where(p => !p.Title.Contains("is not", StringComparison.Ordinal)).ToList();
            }

            problems.AddRange(judged);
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
                var targets = probe.Boxes.Where(box => box.Kind == BoxKind.Field || (box.Kind == BoxKind.Button && IsSubmitText(box.Text))).ToList();
                problems.AddRange(LayoutRules.AboveKeyboard(targets, webView, probe.PixelRatio, keyboardFrame, screen));
            }
        }

        _report.Add(_deviceName, _profileName, screen, problems, relative);
        if (problems.Count > 0)
        {
            _run.Note($"{_profileName} / {screen}: {problems.Count} problem(s)");
        }
    }

    private static bool IsSubmitText(string text) =>
        text.StartsWith("Connect", StringComparison.Ordinal) || text.StartsWith("Log in", StringComparison.Ordinal) || text.StartsWith("Logging", StringComparison.Ordinal);

    private static int MinIconPixels(ScreenRect strip) =>
        Math.Max(20, (strip.Right - strip.Left) * (strip.Bottom - strip.Top) / 1500);

    /// <summary>The pretend phone is what it says: the page's width in CSS pixels is the dp of the profile (within 2).</summary>
    private async Task CheckPretendPhoneAsync(PretendPhone profile)
    {
        var probe = await PageProbeScript.MeasureAsync(_d.Page);
        var width = probe.ViewportWidth;
        var height = probe.ViewportHeight;
        _run.Note($"{profile.Name}: the page is {width:0} x {height:0} CSS px at pixel ratio {probe.PixelRatio:0.00}, text size {probe.HtmlFontPx:0.#} px");
        _report.Note($"{_deviceName} {profile.Name}: page {width:0} x {height:0} CSS px, pixel ratio {probe.PixelRatio:0.00}, html font {probe.HtmlFontPx:0.#} px");
        if (profile.Dp is { } dp)
        {
            var ok = Math.Abs(width - dp.Width) <= 2.5;
            _run.Check(ok, $"{profile.Name} is the pretend phone it should be: the page is {width:0} dp wide ({dp.Width} expected)");
        }
    }
}
