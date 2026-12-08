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
}
