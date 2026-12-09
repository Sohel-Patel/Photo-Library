using System.Globalization;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>What a box on the page is (the rules are different for a button, a text and a photo).</summary>
public enum BoxKind { Text, Button, Link, Field, Tab, Cell, Video }

/// <summary>
/// One thing on the page that a person reads or taps, measured in CSS pixels from the top left of the visible page (what
/// <c>getBoundingClientRect</c> says). "dp" and CSS pixels are the same thing in the phone app (<c>width=device-width</c>).
/// </summary>
/// <param name="Id">A number that is unique on the page (for the parent list).</param>
/// <param name="Ancestors">The ids of the boxes this one lies inside (nearest first). A parent and its child may overlap.</param>
/// <param name="Own">An element of our own page. False for controls we do not own (the browser's video controls): they only give a warning.</param>
/// <param name="Cut">The text or the box is cut by a parent that hides what is outside (overflow hidden), or text spills out of its own box.</param>
/// <param name="CutHow">Words for the report: what is cut and by what.</param>
/// <param name="Ellipsis">The text is shortened with "..." (text-overflow). Meant for a few places only.</param>
/// <param name="Fixed">The box (or a parent) stays in place when the page scrolls: a bar. Scrolled content may pass behind it.</param>
/// <param name="CoveredBy">What is on top of the middle of this box (an overlap that a tap meets), or empty.</param>
/// <param name="Focused">The field that has the focus (the one the keyboard types into).</param>
/// <param name="SubmitOfFocused">The button that sends the form of the focused field (Connect, Log in).</param>
public sealed record PageBox(
    int Id, BoxKind Kind, string Name, string Text, double Left, double Top, double Right, double Bottom,
    IReadOnlyList<int> Ancestors, bool Own = true, bool Cut = false, string CutHow = "", bool Ellipsis = false, string CoveredBy = "", bool Fixed = false,
    bool Focused = false, bool SubmitOfFocused = false)
{
    public double Width => Right - Left;

    public double Height => Bottom - Top;

    /// <summary>"button 'Log out'" for the report.</summary>
    public string Describe() =>
        $"{Kind.ToString().ToLowerInvariant()} {(Name.Length > 0 ? Name : "(no name)")}{(Text.Length > 0 ? $" \"{Short(Text)}\"" : "")}";

    private static string Short(string text) => text.Length <= 36 ? text : text[..33] + "...";
}

/// <summary>
/// The open question dialog (task 3.Rc-1, rule R9), in CSS pixels: its box, how tall its content is against what it shows
/// (<paramref name="ScrollHeight"/> &gt; <paramref name="ClientHeight"/> = it must scroll inside), and the texts and buttons of it that are NOT
/// fully in sight (cut by the window or scrolled out of the dialog), for example its title.
/// </summary>
public sealed record DialogBox(double Top, double Bottom, double ScrollHeight, double ClientHeight, IReadOnlyList<string> OutOfSight)
{
    public double Height => Bottom - Top;
}

/// <summary>A number the page gave back, with the page's numbers that the rules need.</summary>
public sealed record PageProbe(
    double ViewportWidth, double ViewportHeight, double ScrollWidth, double ClientWidth, double ScrollY, double MaxScrollY,
    double PixelRatio, double HtmlFontPx, string Layer, IReadOnlyList<PageBox> Boxes,
    double BottomBarTop, double ContentBottom, double EnvTop, double EnvBottom, double EnvLeft, double EnvRight,
    double SafeBandHeight, double AppTop, string BodyBackground, int VideoControls, double RefTextHeight = 0, DialogBox? Dialog = null,
    bool HasFocusedField = false,
    bool ViewerOpen = false)
{
    /// <summary>True when the page can scroll down (more content than the window).</summary>
    public bool CanScroll => MaxScrollY > 1;

    public bool AtTop => ScrollY <= 1;

    public bool AtEnd => ScrollY >= MaxScrollY - 1;
}

/// <summary>One thing that is wrong, for the report: the rule (R1 to R7), a short title, what exactly, and the pretend phone and screen it happened on.</summary>
public sealed record LayoutProblem(string Rule, string Title, string Detail)
{
    /// <summary>The same problem on another pretend phone has the same key (the numbers are not in it), so the report can group them.</summary>
    public string Key => $"{Rule}|{Title}";
}

/// <summary>
/// The rules R1 to R7 of check 3.R, on plain numbers: no phone, no browser. They are tested with made-up pages
/// (<c>tests/PhotoLibrary.VisualChecks.Tests/LayoutRulesTests.cs</c>). Allowed exceptions are named in the call, never hidden in the rule.
/// </summary>
public static class LayoutRules
{
    /// <summary>The size a tap target must have (decision Q6): 44 x 44 dp.</summary>
    public const double MinTarget = 44;

    private const double Tolerance = 1.0;

    // ---------------------------------------------------------------------------------------------------------------------
    // R1: not off the screen
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// No sideways scroll bar, and every box inside the window across. Up and down it depends on where the page is: at the top the first
    /// boxes must not be above the window, at the end the last ones must not be below it; a page that cannot scroll must fit as a whole.
    /// A box that is wider than the window and sticks out on the right is listed with how far.
    /// </summary>
    public static IReadOnlyList<LayoutProblem> OffScreen(PageProbe page)
    {
        var problems = new List<LayoutProblem>();
        if (page.ScrollWidth > page.ClientWidth + Tolerance)
        {
            problems.Add(new LayoutProblem("R1", "The page scrolls sideways",
                F($"the page is {page.ScrollWidth:0} wide but the window shows {page.ClientWidth:0}")));
        }

        foreach (var box in page.Boxes)
        {
            if (box.Left < -Tolerance || box.Right > page.ViewportWidth + Tolerance)
            {
                problems.Add(new LayoutProblem("R1", $"{box.Describe()} is off the screen across",
                    F($"it lies from {box.Left:0} to {box.Right:0} but the window is {page.ViewportWidth:0} wide")));
            }
            else if ((!page.CanScroll || page.AtTop) && box.Top < -Tolerance && box.Bottom > 0)
            {
                problems.Add(new LayoutProblem("R1", $"{box.Describe()} is above the top of the screen",
                    F($"it starts at {box.Top:0}")));
            }
            else if ((!page.CanScroll || page.AtEnd) && box.Bottom > page.ViewportHeight + Tolerance && box.Top < page.ViewportHeight)
            {
                problems.Add(new LayoutProblem("R1", $"{box.Describe()} is below the bottom of the screen",
                    F($"it ends at {box.Bottom:0} but the window is {page.ViewportHeight:0} high")));
            }
        }

        return problems;
    }

    // ---------------------------------------------------------------------------------------------------------------------
    // R2: not cut off
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A text or a button that is cut by its parent, or whose text spills out of its box, or that is shortened with "...". The names in
    /// <paramref name="ellipsisAllowed"/> may be shortened (a title that is meant to end in "...").
    /// </summary>
    public static IReadOnlyList<LayoutProblem> CutOff(PageProbe page, IReadOnlyCollection<string>? ellipsisAllowed = null)
    {
        var problems = new List<LayoutProblem>();
        foreach (var box in page.Boxes.Where(box => box.Kind != BoxKind.Cell))
        {
            if (box.Cut)
            {
                problems.Add(new LayoutProblem("R2", $"{box.Describe()} is cut off", box.CutHow));
            }

            if (box.Ellipsis && ellipsisAllowed?.Contains(box.Name, StringComparer.Ordinal) != true)
            {
                problems.Add(new LayoutProblem("R2", $"{box.Describe()} is shortened with \"...\"", "its text does not fit and the page cuts it"));
            }
        }

        return problems;
    }

    // ---------------------------------------------------------------------------------------------------------------------
    // R3: nothing overlaps
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Two boxes (text, button, field, tab) that cover each other by more than 2 pixels both ways, and a button or tab or field whose middle
    /// is covered by something else. A parent and its child may overlap. Photos in the grid are not compared with each other.
    /// </summary>
    public static IReadOnlyList<LayoutProblem> Overlaps(PageProbe page)
    {
        var problems = new List<LayoutProblem>();
        var boxes = page.Boxes.Where(box => box.Kind is not (BoxKind.Cell or BoxKind.Video)).ToList();
        for (var i = 0; i < boxes.Count; i++)
        {
            for (var j = i + 1; j < boxes.Count; j++)
            {
                var a = boxes[i];
                var b = boxes[j];
                if (a.Ancestors.Contains(b.Id) || b.Ancestors.Contains(a.Id))
                {
                    continue;
                }

                // Scrolled content that passes behind a bar that stays in place is normal (the end of the page is judged by LastItemAboveBar).
                if (a.Fixed != b.Fixed)
                {
                    continue;
                }

                var across = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                var down = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                if (across > 2 && down > 2)
                {
                    problems.Add(new LayoutProblem("R3", $"{a.Describe()} and {b.Describe()} overlap",
                        F($"they cover each other by {across:0} x {down:0}")));
                }
            }
        }

        foreach (var box in page.Boxes.Where(box => box.CoveredBy.Length > 0))
        {
            problems.Add(new LayoutProblem("R3", $"{box.Describe()} is covered by {box.CoveredBy}", "a tap on its middle would hit the other thing"));
        }

        return problems;
    }

    /// <summary>At the end of a scrolled page, the last item must be fully above the bottom bar (there is a bar when <see cref="PageProbe.BottomBarTop"/> is not 0).</summary>
    public static IReadOnlyList<LayoutProblem> LastItemAboveBar(PageProbe page)
    {
        if (page.BottomBarTop <= 0 || !page.AtEnd || page.ContentBottom <= 0 || page.ContentBottom <= page.BottomBarTop + Tolerance)
        {
            return [];
        }

        return [new LayoutProblem("R3", "The last item of the page is under the bottom bar",
            F($"at the end of the page the content reaches {page.ContentBottom:0} but the bottom bar starts at {page.BottomBarTop:0}"))];
    }

    // ---------------------------------------------------------------------------------------------------------------------
    // R4: safe area
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What is under the status bar, the camera, the keyboard or the navigation bar: nothing you read or tap may be there. Everything is in
    /// real screen pixels. <paramref name="webView"/> is where the page starts on the screen, <paramref name="ratio"/> the pixel ratio.
    /// </summary>
    public static IReadOnlyList<LayoutProblem> UnderBars(
        PageProbe page, ScreenRect webView, double ratio, ScreenRect? statusBar, ScreenRect? navigationBar, IReadOnlyList<ScreenRect> cutouts)
    {
        var problems = new List<LayoutProblem>();
        var zones = new List<(string Name, ScreenRect Rect)>();
        if (statusBar is not null)
        {
            zones.Add(("the status bar", statusBar));
        }

        if (navigationBar is not null)
        {
            zones.Add(("the navigation bar", navigationBar));
        }

        zones.AddRange(cutouts.Select(cutout => ("the camera", cutout)));

        // A box may reach up to ONE dp into a bar without it being a problem: the page's size in CSS pixels is not a whole number on many
        // phones (at pixel ratio 3.5 the page is 891.43 dp high), and the rounding alone gives 1 dp (task 3.Rc-1: false alarms on P6).
        var allowed = Math.Max(2, ratio + 0.5);

        foreach (var box in page.Boxes)
        {
            // Only the part of the box that is inside the page window counts: the WebView clips the rest (a photo half scrolled out
            // at the top is cut by the window, it is not under the status bar). A box that is scrolled away is not under anything.
            if (box.Bottom <= 0 || box.Top >= page.ViewportHeight || box.Right <= 0 || box.Left >= page.ViewportWidth)
            {
                continue;
            }

            var left = (Math.Max(box.Left, 0) * ratio) + webView.Left;
            var right = (Math.Min(box.Right, page.ViewportWidth) * ratio) + webView.Left;
            var top = (Math.Max(box.Top, 0) * ratio) + webView.Top;
            var bottom = (Math.Min(box.Bottom, page.ViewportHeight) * ratio) + webView.Top;

            foreach (var (name, zone) in zones)
            {
                var across = Math.Min(right, zone.Right) - Math.Max(left, zone.Left);
                var down = Math.Min(bottom, zone.Bottom) - Math.Max(top, zone.Top);
                // A bit of a box under a bar is a real problem only when you can hardly read or tap it: more than 1 dp of it (and more than 2 px).
                if (across > allowed && down > allowed)
                {
                    problems.Add(new LayoutProblem("R4", $"{box.Describe()} is under {name}",
                        F($"{down / ratio:0} dp of it lie under {name}")));
                }
            }
        }

        return problems;
    }

    /// <summary>
    /// The double gap: the top space has ONE source. MAUI keeps the page below the status bar (the WebView starts at the bottom of the bar);
    /// if the page ALSO adds space above itself (the CSS safe-area, the <c>status-bar-safe-area</c> element) the gap is twice as big, and a
    /// coloured band (purple) can show. <paramref name="webViewTop"/> and <paramref name="statusBarBottom"/> are screen pixels.
    /// </summary>
    public static IReadOnlyList<LayoutProblem> ExtraTopSpace(PageProbe page, int webViewTop, int? statusBarBottom, double ratio)
    {
        var problems = new List<LayoutProblem>();
        var frameKeepsPageBelowBar = statusBarBottom is { } bar && webViewTop >= bar - 1;

        if (page.EnvTop > Tolerance)
        {
            problems.Add(new LayoutProblem("R4", "The page adds a top space of its own from env(safe-area-inset-top)",
                F($"env() says {page.EnvTop:0} dp{(frameKeepsPageBelowBar ? " and the frame already keeps the page below the status bar: a double gap" : "")}")));
        }

        if (page.SafeBandHeight > Tolerance)
        {
            problems.Add(new LayoutProblem("R4", "The status-bar-safe-area element is on the page",
                F($"it is {page.SafeBandHeight:0} dp high{(frameKeepsPageBelowBar ? " on top of the frame's own gap: a double gap" : "")} (its colour can show as a band)")));
        }
        else if (page.AppTop > 2 && page.EnvTop <= Tolerance)
        {
            problems.Add(new LayoutProblem("R4", "The page's first element starts below the top for another reason",
                F($"it starts {page.AppTop:0} dp down")));
        }

        if (statusBarBottom is { } barBottom && webViewTop > barBottom + (2 * ratio))
        {
            problems.Add(new LayoutProblem("R4", "A gap between the status bar and the page",
                F($"the page starts {(webViewTop - barBottom) / ratio:0} dp below the status bar")));
        }

        return problems;
    }

    // ---------------------------------------------------------------------------------------------------------------------
    // R6: keyboard
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>Boxes that lie (partly) under the keyboard, in screen pixels.</summary>
    public static IReadOnlyList<LayoutProblem> AboveKeyboard(IReadOnlyList<PageBox> boxes, ScreenRect webView, double ratio, ScreenRect keyboard, string screen)
    {
        var problems = new List<LayoutProblem>();
        foreach (var box in boxes)
        {
            var bottom = (box.Bottom * ratio) + webView.Top;
            var top = (box.Top * ratio) + webView.Top;
            if (bottom > keyboard.Top + 1 && top < keyboard.Bottom)
            {
                problems.Add(new LayoutProblem("R6", $"{box.Describe()} is under the keyboard on {screen}",
                    F($"it ends at {bottom:0} px and the keyboard starts at {keyboard.Top} px")));
            }
        }

        return problems;
    }

    /// <summary>
    /// R6, the field you type in (task 3.Rc-1): with the keyboard open and the page as Android and the WebView left it (the check does not
    /// scroll), the FOCUSED field must be fully on the page and above the keyboard. Before 3.Rc-1 the check scrolled to the end first, which can
    /// scroll the focused field away and hid the problem.
    /// </summary>
    public static IReadOnlyList<LayoutProblem> FocusedFieldVisible(PageProbe page, ScreenRect webView, ScreenRect keyboard, string screen)
    {
        var field = page.Boxes.FirstOrDefault(box => box.Focused);
        if (field is null)
        {
            return [new LayoutProblem("R6", $"No field has the focus on {screen}",
                page.HasFocusedField
                    ? "the focused field is not on the page at all (scrolled out of sight or hidden)"
                    : "the keyboard is open but no field of the page has the focus")];
        }

        if (field.Top < -Tolerance || field.Bottom > page.ViewportHeight + Tolerance)
        {
            return [new LayoutProblem("R6", $"The field you type in is not on the screen on {screen}",
                F($"{field.Describe()} lies from {field.Top:0} to {field.Bottom:0} dp, the page shows 0 to {page.ViewportHeight:0}"))];
        }

        return AboveKeyboard([field], webView, page.PixelRatio, keyboard, screen)
            .Select(problem => problem with { Title = $"The field you type in ({field.Describe()}) is under the keyboard on {screen}" })
            .ToList();
    }

    /// <summary>
    /// R6, the button of the form (task 3.Rc-1): with the keyboard open, a person can scroll to the form's button (Connect, Log in). The check
    /// scrolls the page to its END and then the button must be above the keyboard. If the page cannot scroll far enough (on Android 15 and 16
    /// the WebView keeps its size and the keyboard lies OVER the page), the button stays hidden: that is the problem this finds.
    /// </summary>
    public static IReadOnlyList<LayoutProblem> SubmitReachable(PageProbe pageAtEnd, ScreenRect webView, ScreenRect keyboard, string screen)
    {
        var button = pageAtEnd.Boxes.FirstOrDefault(box => box.SubmitOfFocused);
        if (button is null)
        {
            return [];
        }

        return AboveKeyboard([button], webView, pageAtEnd.PixelRatio, keyboard, screen)
            .Select(problem => problem with
            {
                Title = $"The button {button.Describe()} stays under the keyboard on {screen}",
                Detail = problem.Detail + " (even with the page scrolled to its end)",
            })
            .ToList();
    }

    // ---------------------------------------------------------------------------------------------------------------------
    // R9: a question dialog fits on the screen (task 3.Rc-1)
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The open question dialog must fit on the screen: its whole box inside the window, its content not taller than what it shows, and every
    /// text and button of it in sight. A dialog taller than the screen (the title out of sight in landscape with big text) was missed in 3.Rb.
    /// </summary>
    public static IReadOnlyList<LayoutProblem> DialogFits(PageProbe page)
    {
        if (page.Dialog is not { } dialog)
        {
            return [];
        }

        var tooTall = dialog.Top < -Tolerance || dialog.Bottom > page.ViewportHeight + Tolerance || dialog.ScrollHeight > dialog.ClientHeight + Tolerance;
        if (!tooTall && dialog.OutOfSight.Count == 0)
        {
            return [];
        }

        var parts = new List<string>
        {
            F($"the dialog lies from {dialog.Top:0} to {dialog.Bottom:0} dp in a window of {page.ViewportHeight:0} dp, its content is {dialog.ScrollHeight:0} dp for {dialog.ClientHeight:0} dp of room"),
        };
        if (dialog.OutOfSight.Count > 0)
        {
            parts.Add("out of sight: " + string.Join(", ", dialog.OutOfSight));
        }

        return [new LayoutProblem("R9", "The question dialog does not fit on the screen", string.Join("; ", parts))];
    }

    // ---------------------------------------------------------------------------------------------------------------------
    // the pretend phone itself
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// How wide the page of a pretend phone should be, in dp: the screen's width in pixels minus the room Android's frame keeps on the sides
    /// (camera, a navigation bar on a side; <see cref="ScreenInsets.SideRoom"/>), divided by the pixel ratio. On its side the frame leaves room for
    /// the camera, so P7 on the Pixel 9 emulator is 753 dp wide, not 800 (task 3.Rc-1).
    /// </summary>
    public static double ExpectedPageWidth(int screenWidthPx, int density, (int Left, int Right) sideRoom) =>
        (screenWidthPx - sideRoom.Left - sideRoom.Right) * 160.0 / density;

    // ---------------------------------------------------------------------------------------------------------------------
    // R7: big enough to tap
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Buttons, links, tabs, fields and photos of the app: at least 44 x 44 dp. Controls we do not own (<see cref="PageBox.Own"/> false)
    /// give a warning only (the second list).
    /// </summary>
    public static (IReadOnlyList<LayoutProblem> Problems, IReadOnlyList<LayoutProblem> Warnings) TooSmall(PageProbe page)
    {
        var problems = new List<LayoutProblem>();
        var warnings = new List<LayoutProblem>();
        foreach (var box in page.Boxes.Where(box => box.Kind is BoxKind.Button or BoxKind.Link or BoxKind.Field or BoxKind.Tab or BoxKind.Cell or BoxKind.Video))
        {
            if (box.Width >= MinTarget - 0.5 && box.Height >= MinTarget - 0.5)
            {
                continue;
            }

            var detail = F($"it is {box.Width:0} x {box.Height:0} dp, a tap target needs {MinTarget:0} x {MinTarget:0}");
            if (box.Own)
            {
                problems.Add(new LayoutProblem("R7", $"{box.Describe()} is too small to tap", detail));
            }
            else
            {
                warnings.Add(new LayoutProblem("R7", $"{box.Describe()} is small (not ours: only a warning)", detail));
            }
        }

        return (problems, warnings);
    }

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
