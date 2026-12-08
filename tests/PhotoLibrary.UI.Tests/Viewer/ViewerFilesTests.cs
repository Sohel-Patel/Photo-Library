using System.Globalization;
using System.Text.RegularExpressions;
using PhotoLibrary.UI.Tests.Styles;

namespace PhotoLibrary.UI.Tests.Viewer;

/// <summary>
/// Task 3.3e: rules of the viewer that live in the style sheet, the script and the page markup (a browser is needed to run them,
/// so here the files are read as text; the real swipe is checked on a computer and on the phone by checks 2.5 and 3.3).
/// </summary>
public sealed class ViewerFilesTests
{
    private static readonly string Css = RepoFiles.Read("src", "PhotoLibrary.UI", "wwwroot", "css", "photolibrary.css");
    private static readonly string Script = RepoFiles.Read("src", "PhotoLibrary.UI", "wwwroot", "js", "viewer.js");
    private static readonly string Markup = RepoFiles.Read("src", "PhotoLibrary.UI", "Components", "Viewer", "PhotoViewer.razor");

    // The text between the braces of the media block that starts with this query (its inner rules included).
    private static string MediaBlock(string query)
    {
        var start = Css.IndexOf("@media " + query, StringComparison.Ordinal);
        Assert.True(start >= 0, $"no @media {query} in the shared style sheet");
        var open = Css.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < Css.Length; i++)
        {
            depth += Css[i] == '{' ? 1 : Css[i] == '}' ? -1 : 0;
            if (depth == 0)
            {
                return Css[(open + 1)..i];
            }
        }

        throw new InvalidOperationException("the media block does not end");
    }

    // The text between the braces of the first plain rule with exactly this selector.
    private static string RuleBody(string text, string selector)
    {
        var match = Regex.Match(text, @"(^|\n)[ \t]*" + Regex.Escape(selector) + @"\s*\{(?<body>[^}]*)\}");
        Assert.True(match.Success, $"no rule {selector}");
        return match.Groups["body"].Value;
    }

    private static double Constant(string name)
    {
        var match = Regex.Match(Script, @"const " + name + @"\s*=\s*(?<value>[0-9.]+);");
        Assert.True(match.Success, $"no constant {name} in viewer.js");
        return double.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture);
    }

    // ----- No arrows on touch screens -----

    [Fact]
    public void ArrowButtons_AreHiddenOnTouchScreens()
    {
        var touch = MediaBlock("(hover: none), (pointer: coarse)");

        Assert.Contains("display: none", RuleBody(touch, ".viewer-nav"));
    }

    [Fact]
    public void ArrowButtons_AreNotHiddenAnywhereElse_SoAComputerWithAMouseKeepsThem()
    {
        var withoutTouchBlock = Css.Replace(MediaBlock("(hover: none), (pointer: coarse)"), "");

        foreach (Match rule in Regex.Matches(withoutTouchBlock, @"\.viewer-(nav|prev|next)\s*\{(?<body>[^}]*)\}"))
        {
            Assert.DoesNotContain("display: none", rule.Groups["body"].Value);
            Assert.DoesNotContain("visibility: hidden", rule.Groups["body"].Value);
        }
    }

    [Fact]
    public void ArrowButtons_AreStillInThePage_ForTheKeyboardAndTheMouse()
    {
        Assert.Contains("data-testid=\"viewer-previous\"", Markup);
        Assert.Contains("data-testid=\"viewer-next\"", Markup);
        Assert.Contains("case 'ArrowLeft'", Script); // the keyboard arrows work on every screen
        Assert.Contains("case 'ArrowRight'", Script);
    }

    // ----- The slides -----

    [Fact]
    public void TheViewer_KeepsTouchActionNone_SoThePageBehindNeverScrollsOrZooms()
    {
        Assert.Contains("touch-action: none", RuleBody(Css, ".viewer"));
    }

    [Fact]
    public void Neighbours_StandBesideTheShownItem_BeforeTheScriptHasRun()
    {
        Assert.Contains("translate3d(-100%", Css);
        Assert.Contains("translate3d(100%", Css);
        Assert.Contains(".viewer-stage[data-slot=\"-1\"]", Css);
        Assert.Contains(".viewer-stage[data-slot=\"1\"]", Css);
    }

    [Fact]
    public void ThePage_NeverWritesAStyleOnASlide_OnlyTheScriptMovesIt()
    {
        var tag = Regex.Match(Markup, "<div class=\"viewer-stage\"[^>]*>", RegexOptions.Singleline).Value;

        Assert.NotEmpty(tag);
        Assert.DoesNotContain("style=", tag);
        Assert.Contains("slide.style.transform", Script);
        Assert.Contains("new MutationObserver", Script); // puts the slides right again when the page changed them
    }

    [Fact]
    public void OnlyTheShownItem_GetsAVideoPlayer_ANeighbourVideoIsOnlyItsPoster()
    {
        Assert.Contains("@if (shown && slide.Kind == ViewerKind.Video)", Markup);
        Assert.Single(Regex.Matches(Markup, "<video "));
    }

    [Fact]
    public void OnlyTheShownItem_HasTheTestIdsTheChecksLookFor()
    {
        Assert.Contains("@(shown ? \"viewer-stage\" : \"viewer-neighbour-stage\")", Markup);
        Assert.Contains("@(shown ? \"viewer-small\" : \"viewer-neighbour-small\")", Markup);
        Assert.Contains("@(shown ? \"viewer-preview\" : \"viewer-neighbour-preview\")", Markup);
    }

    [Fact]
    public void NeighbourSlides_AreHiddenFromScreenReaders()
    {
        Assert.Contains("aria-hidden=\"@(shown ? null : \"true\")\"", Markup);
    }

    // ----- The swipe -----

    [Fact]
    public void TheMouse_DoesNotSwipe()
    {
        Assert.Contains("event.pointerType === 'mouse'", Script);
    }

    [Fact]
    public void AMoveUpOrDown_AndASecondFinger_EndTheDrag()
    {
        Assert.Contains("Math.abs(dx) < Math.abs(dy)", Script); // up or down: not ours
        Assert.Contains("if (!event.isPrimary)", Script); // a second finger (pinch)
        Assert.Contains("onPointerCancel", Script);
    }

    [Fact]
    public void AFingerOnTheVideoControlBar_BelongsToTheVideo()
    {
        Assert.Contains("isOnVideoControls(event)", Script);
        Assert.Contains("document.fullscreenElement", Script);
        Assert.Equal(64, Constant("VIDEO_CONTROLS_PX"));
    }

    [Fact]
    public void AtTheFirstAndLastItem_ThePictureOnlyStretchesALittle()
    {
        Assert.Contains("const rubber", Script);
        Assert.Contains("slideAt(dx < 0 ? 1 : -1) ? dx : rubber(dx)", Script); // follows the finger fully only where a slide is
    }

    [Fact]
    public void AShortSlowSwipe_IsBelowBothLimits_SoThePictureSpringsBack()
    {
        // A swipe of 60 px that took 600 ms on a 390 px wide screen (the check's "slow and short" swipe).
        const double width = 390;
        const double distance = 60;
        const double speed = distance / 600;

        Assert.True(distance < width * Constant("COMMIT_FRACTION"), "60 px must not be far enough");
        Assert.True(speed < Constant("FLICK_PX_PER_MS"), "60 px in 600 ms must not be a flick");
    }

    [Fact]
    public void ALongSwipe_AndAQuickFlick_BothGoOn()
    {
        const double width = 390;
        Assert.True(300 >= width * Constant("COMMIT_FRACTION"), "a swipe across most of the screen is far enough");

        // 80 px in 100 ms is quick (0.8 px/ms) and at least the minimum length.
        Assert.True(80.0 / 100 >= Constant("FLICK_PX_PER_MS"));
        Assert.True(80 >= Constant("FLICK_MIN_PX"));
    }

    [Fact]
    public void TheLimits_AreSensible()
    {
        Assert.InRange(Constant("COMMIT_FRACTION"), 0.15, 0.5); // not a tiny nudge, not nearly the whole screen
        Assert.InRange(Constant("SLIDE_MS"), 100, 400); // quick, but not a jump
        Assert.InRange(Constant("SPRING_MS"), 100, 400);
        Assert.True(Constant("FLICK_MIN_PX") >= Constant("LOCK_PX"), "a flick is longer than the first move that only decides the direction");
    }

    // ----- Reduced motion -----

    [Fact]
    public void ReducedMotion_StopsEveryAnimation_InTheStyleSheet()
    {
        var reduced = MediaBlock("(prefers-reduced-motion: reduce)");

        Assert.Contains("transition: none !important", RuleBody(reduced, ".viewer-stage")); // also beats the one the script writes
        Assert.Contains("transition: none", RuleBody(reduced, ".viewer-preview"));
    }

    [Fact]
    public void ReducedMotion_MeansThePictureDoesNotFollowTheFinger_InTheScript()
    {
        Assert.Contains("matchMedia('(prefers-reduced-motion: reduce)')", Script);
        Assert.Contains("if (reduceMotion.matches)", Script); // no drag-follow
        Assert.Contains("wanted && !reduceMotion.matches && slideAt(direction)", Script); // no slide, the item just changes
    }

    [Fact]
    public void KeysAndButtons_ChangeTheItemAtOnce_WithoutASlide()
    {
        // Only a swipe slides. A key press goes straight to the page (so checks that walk a whole library stay fast).
        var keyCode = Script[Script.IndexOf("case 'ArrowLeft'", StringComparison.Ordinal)..Script.IndexOf("case 'Tab'", StringComparison.Ordinal)];

        Assert.DoesNotContain("slideTo", keyCode);
        Assert.Contains("OnPrevious", keyCode);
        Assert.Contains("OnNext", keyCode);
    }

    [Fact]
    public void ArrowButtonsAndTabKey_IgnoreButtonsThatAreNotOnTheScreen()
    {
        // The arrows are display: none on a touch screen: they must not be the "first" or "last" thing the Tab key goes to.
        Assert.Contains("getClientRects().length > 0", Script);
    }

    // ----- Tap to hide the bar (task 3.3f-1) -----

    [Fact]
    public void HiddenBar_IsInertAndHiddenFromScreenReaders()
    {
        // The top bar and both arrow buttons: Tab cannot reach them and a screen reader skips them while they are hidden.
        Assert.Equal(3, Regex.Matches(Markup, "inert=\"@State\\.ControlsHidden\"").Count);
        Assert.Equal(3, Regex.Matches(Markup, "aria-hidden=\"@\\(State\\.ControlsHidden \\? \"true\" : null\\)\"").Count);
        Assert.Contains("data-controls-hidden=\"@(State.ControlsHidden ? \"true\" : \"false\")\"", Markup);
        Assert.Contains("!element.closest('[inert]')", Script); // the Tab key skips them too
    }

    [Fact]
    public void HiddenBar_OnlyFadesOut_SoNothingJumps()
    {
        var hidden = Regex.Match(Css, @"\.viewer\[data-controls-hidden=""true""\] \.viewer-bar,\s*\.viewer\[data-controls-hidden=""true""\] \.viewer-nav\s*\{(?<body>[^}]*)\}");

        Assert.True(hidden.Success, "no rule for the hidden bar and arrows");
        Assert.Contains("opacity: 0", hidden.Groups["body"].Value);
        Assert.Contains("pointer-events: none", hidden.Groups["body"].Value);
        Assert.DoesNotContain("display", hidden.Groups["body"].Value); // they keep their place and size
        Assert.DoesNotContain("height", hidden.Groups["body"].Value);

        // The picture area does not depend on the bar: it is placed by its own rule, and the bar is not part of the page's flow.
        Assert.DoesNotContain("data-controls-hidden", RuleBody(Css, ".viewer-stage"));
        Assert.Contains("position: absolute", RuleBody(Css, ".viewer-bar"));
    }

    [Fact]
    public void TheMessages_AreNotPartOfTheHiddenBar()
    {
        // The Download message and the errors are outside the bar and not covered by the rule that hides it.
        var bar = Markup[Markup.IndexOf("<div class=\"viewer-bar\"", StringComparison.Ordinal)..Markup.IndexOf("@foreach (var slide", StringComparison.Ordinal)];

        Assert.DoesNotContain("viewer-error", bar);
        Assert.DoesNotContain("viewer-note", bar);
        Assert.DoesNotContain("data-controls-hidden", CssRuleText(".viewer-error"));
        Assert.DoesNotContain("data-controls-hidden", CssRuleText(".viewer-note"));
    }

    // The CSS rules whose selector list contains this exact selector (the text of the whole rule, selector included).
    private static string CssRuleText(string selector) =>
        string.Join('\n', Regex.Matches(Css, @"[^{}]*\{[^}]*\}").Select(match => match.Value).Where(rule => rule.Split('{')[0].Split(',').Select(s => s.Trim()).Contains(selector)));

    [Fact]
    public void ReducedMotion_HasNoFadeOfTheBar()
    {
        var reduced = MediaBlock("(prefers-reduced-motion: reduce)");
        var rule = Regex.Match(reduced, @"\.viewer-bar,\s*\.viewer-nav\s*\{(?<body>[^}]*)\}");

        Assert.True(rule.Success, "no reduced-motion rule for the bar and the arrows");
        Assert.Contains("transition: none", rule.Groups["body"].Value);
    }

    [Fact]
    public void ATap_WaitsForADoubleTap_BeforeItHidesTheBar()
    {
        Assert.Contains("setTimeout(flushPending, DOUBLE_TAP_MS)", Script);
        Assert.Contains("isDoubleTap(pending", Script);
        Assert.Contains("clearTimeout(pending.timer)", Script); // the second tap of a double tap stops the single tap
        Assert.Contains("import { DOUBLE_TAP_MS, isDoubleTap, isTap } from './viewer-zoom.js'", Script);
    }

    [Fact]
    public void ATapOnAButtonTheBarTheArrowsALinkAVideoAMessageOrTheDialog_IsNotATap()
    {
        var targets = Regex.Match(Script, @"closest\?\.\('(?<list>[^']*)'\);").Groups["list"].Value;

        foreach (var part in new[] { "button", "a", "dialog", "video", ".viewer-bar", ".viewer-nav", ".viewer-note", ".viewer-error" })
        {
            Assert.Contains(part, targets.Split(',').Select(p => p.Trim()));
        }

        Assert.Contains("document.querySelector('dialog[open]')", Script);
    }

    [Fact]
    public void OnAVideo_TheTapCodeOnlyListens_AndNeverPreventsTheDefault()
    {
        var section = Script[Script.IndexOf("// ---- A tap on the picture", StringComparison.Ordinal)..Script.IndexOf("// ---- The page behind does not scroll", StringComparison.Ordinal)];
        var taps = string.Join('\n', section.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))); // the code, not its comments

        Assert.DoesNotContain("preventDefault", taps);
        Assert.DoesNotContain("stopPropagation", taps);
    }

    [Fact]
    public void TabKey_ShowsAHiddenBar_AndTheTapCallbacksExist()
    {
        Assert.Contains("OnShowControls", Script);
        Assert.Contains("dotNet.invokeMethodAsync('OnTap')", Script);
        Assert.Contains("public Task OnTap()", Markup);
        Assert.Contains("public Task OnShowControls()", Markup);
    }

    [Fact]
    public void TheMouse_CanTap_ButStillDoesNotSwipe()
    {
        // The tap code takes the primary mouse button; the swipe code still refuses the mouse.
        Assert.Contains("event.pointerType === 'mouse' && event.button !== 0", Script);
        Assert.Contains("event.pointerType === 'mouse' || busy", Script);
    }
}
