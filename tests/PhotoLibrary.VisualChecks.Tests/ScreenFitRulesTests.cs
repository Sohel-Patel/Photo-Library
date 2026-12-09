using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 3.R, the layout rules R1 to R7 and the readers of what Android prints, on made-up pages and made-up text.</summary>
public sealed class ScreenFitRulesTests
{
    private static PageBox Box(int id, BoxKind kind, string name, double left, double top, double right, double bottom, string text = "", int[]? ancestors = null, bool own = true, bool cut = false, bool ellipsis = false, string coveredBy = "", bool fixedBox = false) =>
        new(id, kind, name, text, left, top, right, bottom, ancestors ?? [], own, cut, cut ? "cut by a parent" : "", ellipsis, coveredBy, fixedBox);

    private static PageProbe Page(IReadOnlyList<PageBox> boxes, double width = 360, double height = 700, double scrollY = 0, double maxScrollY = 0, double barTop = 0, double contentBottom = 0,
        double scrollWidth = 0, double envTop = 0, double band = 0, double appTop = 0, string layer = "page") =>
        new(width, height, scrollWidth == 0 ? width : scrollWidth, width, scrollY, maxScrollY, 3, 16, layer, boxes, barTop, contentBottom, envTop, 0, 0, 0, band, appTop, "rgb(244, 245, 247)", 0);

    // ---- R1 ----

    [Fact]
    public void ABoxThatReachesPastTheRightEdge_IsOffTheScreen()
    {
        var page = Page([Box(1, BoxKind.Button, "logout", 200, 10, 400, 60, "Log out")]);

        var problem = Assert.Single(LayoutRules.OffScreen(page));

        Assert.Equal("R1", problem.Rule);
        Assert.Contains("off the screen across", problem.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void APageWiderThanTheWindow_ScrollsSideways()
    {
        var page = Page([], scrollWidth: 420);

        Assert.Contains(LayoutRules.OffScreen(page), problem => problem.Title == "The page scrolls sideways");
    }

    [Fact]
    public void ABoxUnderTheBottomEdge_IsFineWhileThePageCanStillScroll_ButNotAtItsEnd()
    {
        var box = Box(1, BoxKind.Text, "last", 10, 680, 200, 720, "Last");

        Assert.Empty(LayoutRules.OffScreen(Page([box], scrollY: 0, maxScrollY: 500)));
        Assert.Single(LayoutRules.OffScreen(Page([box], scrollY: 500, maxScrollY: 500)));
    }

    [Fact]
    public void APageThatCannotScroll_MustFitAsAWhole()
    {
        Assert.Single(LayoutRules.OffScreen(Page([Box(1, BoxKind.Button, "go", 10, 650, 200, 710, "Go")])));
    }

    // ---- R2 ----

    [Fact]
    public void CutText_IsReported_AndShortenedTextOnlyWhereItIsMeant()
    {
        var page = Page([
            Box(1, BoxKind.Text, "month-label", 10, 10, 200, 50, "December 2026", cut: true),
            Box(2, BoxKind.Text, "viewer-date", 10, 60, 100, 90, "Long title...", ellipsis: true),
            Box(3, BoxKind.Text, "other", 10, 100, 100, 130, "Other long...", ellipsis: true)]);

        var problems = LayoutRules.CutOff(page, ["viewer-date"]);

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, problem => problem.Title.Contains("month-label", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Title.Contains("other", StringComparison.Ordinal));
    }

    // ---- R3 ----

    [Fact]
    public void TwoButtonsThatCoverEachOther_Overlap()
    {
        var page = Page([Box(1, BoxKind.Button, "a", 10, 10, 120, 60, "A"), Box(2, BoxKind.Button, "b", 100, 10, 200, 60, "B")]);

        Assert.Single(LayoutRules.Overlaps(page));
    }

    [Fact]
    public void AParentAndItsChild_MayOverlap_AndTouchingBoxesDoNot()
    {
        var parent = Box(1, BoxKind.Button, "tab", 0, 0, 100, 56, "Photos");
        var child = Box(2, BoxKind.Text, "label", 10, 30, 90, 50, "Photos", ancestors: [1]);
        var next = Box(3, BoxKind.Button, "tab2", 100, 0, 200, 56, "Trash");

        Assert.Empty(LayoutRules.Overlaps(Page([parent, child, next])));
    }

    [Fact]
    public void AButtonWhoseMiddleIsCovered_IsReported()
    {
        var page = Page([Box(1, BoxKind.Button, "go", 10, 600, 200, 660, "Go", coveredBy: "bottom-bar")]);

        Assert.Contains(LayoutRules.Overlaps(page), problem => problem.Title.Contains("covered by bottom-bar", StringComparison.Ordinal));
    }

    [Fact]
    public void AtTheEndOfThePage_TheLastItemMustBeAboveTheBottomBar()
    {
        Assert.Single(LayoutRules.LastItemAboveBar(Page([], scrollY: 400, maxScrollY: 400, barTop: 644, contentBottom: 690)));
        Assert.Empty(LayoutRules.LastItemAboveBar(Page([], scrollY: 400, maxScrollY: 400, barTop: 644, contentBottom: 640)));
        Assert.Empty(LayoutRules.LastItemAboveBar(Page([], scrollY: 0, maxScrollY: 400, barTop: 644, contentBottom: 690))); // not at the end yet
    }

    [Fact]
    public void ScrolledContent_PassingBehindABarThatStaysInPlace_IsNotAnOverlap()
    {
        var month = Box(1, BoxKind.Text, "month-label", 10, 690, 200, 720, "April 2025");
        var tab = Box(2, BoxKind.Tab, "tab-photos", 0, 644, 120, 700, "Photos", fixedBox: true);

        Assert.Empty(LayoutRules.Overlaps(Page([month, tab])));
    }

    [Fact]
    public void ATextThatOverlapsAnotherTextInTheNormalFlow_IsStillAnOverlap()
    {
        var one = Box(1, BoxKind.Text, "one", 10, 100, 200, 130, "One");
        var two = Box(2, BoxKind.Text, "two", 10, 110, 200, 140, "Two");

        Assert.Single(LayoutRules.Overlaps(Page([one, two])));
    }

    // ---- R4 ----

    [Fact]
    public void APhotoHalfScrolledOutOfThePage_IsCutByTheWindow_NotUnderTheStatusBar()
    {
        // The page window starts below the status bar (118 px); the cell is half above the window.
        var status = new ScreenRect(0, 0, 1080, 118);
        var webView = new ScreenRect(0, 118, 1080, 2150);
        var half = Page([Box(1, BoxKind.Cell, "cell", 0, -39, 120, 80)]);

        Assert.Empty(LayoutRules.UnderBars(half, webView, 3, status, null, []));
    }

    [Fact]
    public void ATextUnderTheStatusBar_IsReported_AndOneBelowItIsNot()
    {
        var status = new ScreenRect(0, 0, 1080, 118);
        var under = Page([Box(1, BoxKind.Text, "title", 10, 5, 200, 30, "Title")]);
        var fine = Page([Box(1, BoxKind.Text, "title", 10, 40, 200, 70, "Title")]);
        var webView = new ScreenRect(0, 0, 1080, 2400);

        Assert.Single(LayoutRules.UnderBars(under, webView, 3, status, null, []));
        Assert.Empty(LayoutRules.UnderBars(fine, webView, 3, status, null, []));
    }

    [Fact]
    public void ATextUnderTheCamera_IsReported()
    {
        var camera = new ScreenRect(466, 0, 614, 100);
        var page = Page([Box(1, BoxKind.Text, "title", 150, 5, 210, 25, "Title")], width: 360);

        Assert.Contains(LayoutRules.UnderBars(page, new ScreenRect(0, 0, 1080, 2400), 3, null, null, [camera]), problem => problem.Title.Contains("the camera", StringComparison.Ordinal));
    }

    [Fact]
    public void WhenTheFrameAlreadyKeepsThePageBelowTheBar_AnExtraCssSafeAreaIsADoubleGap()
    {
        var problems = LayoutRules.ExtraTopSpace(Page([], envTop: 40, band: 40), webViewTop: 118, statusBarBottom: 118, ratio: 3);

        Assert.Equal(2, problems.Count);
        Assert.All(problems, problem => Assert.Equal("R4", problem.Rule));
        Assert.Contains(problems, problem => problem.Detail.Contains("double gap", StringComparison.Ordinal));
    }

    [Fact]
    public void WithOneSourceOfTopSpace_ThereIsNoDoubleGap()
    {
        Assert.Empty(LayoutRules.ExtraTopSpace(Page([]), webViewTop: 118, statusBarBottom: 118, ratio: 3));
    }

    [Fact]
    public void AGapBetweenTheStatusBarAndTheWebView_IsReported()
    {
        Assert.Single(LayoutRules.ExtraTopSpace(Page([]), webViewTop: 200, statusBarBottom: 118, ratio: 3));
    }

    // ---- R6 ----

    [Fact]
    public void AFieldAndAButtonUnderTheKeyboard_AreBothReported_AndOneAboveItIsNot()
    {
        var keyboard = new ScreenRect(0, 1400, 1080, 2400);
        var webView = new ScreenRect(0, 118, 1080, 2268);
        var field = Box(1, BoxKind.Field, "login-password", 16, 400, 344, 448);
        var button = Box(2, BoxKind.Button, "button", 16, 460, 344, 508, "Log in");

        var above = Box(3, BoxKind.Field, "server-address", 16, 100, 344, 148); // ends at 562 px, well above the keyboard

        var problems = LayoutRules.AboveKeyboard([field, button, above], webView, 3, keyboard, "login-keyboard");

        Assert.Equal(2, problems.Count);
        Assert.DoesNotContain(problems, problem => problem.Title.Contains("server-address", StringComparison.Ordinal));
    }

    // ---- R7 ----

    [Fact]
    public void AnOwnButtonUnder44Dp_Fails_ButAControlWeDoNotOwnOnlyWarns()
    {
        var page = Page([Box(1, BoxKind.Button, "tiny", 10, 10, 40, 40, "x"), Box(2, BoxKind.Video, "video", 10, 100, 300, 130, own: false), Box(3, BoxKind.Button, "ok", 10, 200, 200, 248, "OK")]);

        var (problems, warnings) = LayoutRules.TooSmall(page);

        Assert.Single(problems);
        Assert.Single(warnings);
        Assert.Equal("R7", problems[0].Rule);
    }

    // ---- reading Android ----

    private const string Android13 = """
        InsetsSource type=ITYPE_STATUS_BAR frame=[0,0][1080,118] visible=true insetsRoundedCornerFrame=false
        InsetsSource type=ITYPE_NAVIGATION_BAR frame=[0,2268][1080,2400] visible=true insetsRoundedCornerFrame=false
        InsetsSource type=ITYPE_IME frame=[0,0][0,0] visible=false insetsRoundedCornerFrame=false
        mDisplayCutout=DisplayCutout{insets=Rect(0, 118 - 0, 0) waterfall=Insets{left=0, top=0, right=0, bottom=0} boundingRect={Bounds=[Rect(0, 0 - 0, 0), Rect(-4, 0 - 152, 118), Rect(0, 0 - 0, 0), Rect(0, 0 - 0, 0)]} cutoutPathParserInfo={x}}
        """;

    private const string Android16 = """
        InsetsSource id=3 type=statusBars frame=[0,0][1080,99] visible=true
        InsetsSource id=4 type=navigationBars frame=[0,2331][1080,2424] visible=true
        InsetsSource id=5 type=ime frame=[0,1480][1080,2424] visible=true
        """;

    [Fact]
    public void TheBars_AreReadFromTheOldAndTheNewFormat()
    {
        Assert.Equal(new ScreenRect(0, 0, 1080, 118), ScreenInsets.StatusBar(Android13));
        Assert.Equal(new ScreenRect(0, 2268, 1080, 2400), ScreenInsets.NavigationBar(Android13));
        Assert.Equal(new ScreenRect(0, 0, 1080, 99), ScreenInsets.StatusBar(Android16));
        Assert.Equal(new ScreenRect(0, 2331, 1080, 2424), ScreenInsets.NavigationBar(Android16));
    }

    [Fact]
    public void ABarThatCannotBeRead_IsNull_NeverZero()
    {
        Assert.Null(ScreenInsets.StatusBar("nothing useful here"));
    }

    [Fact]
    public void TheKeyboard_IsOnlyThereWhileItIsVisible()
    {
        Assert.Null(ScreenInsets.Keyboard(Android13)); // frame [0,0][0,0], not visible
        Assert.Equal(new ScreenRect(0, 1480, 1080, 2424), ScreenInsets.Keyboard(Android16));
    }

    [Fact]
    public void TheCameraHole_IsReadFromTheBoundsOfTheDisplayCutout()
    {
        var hole = Assert.Single(ScreenInsets.Cutouts(Android13));

        Assert.Equal(new ScreenRect(-4, 0, 152, 118), hole);
        Assert.Empty(ScreenInsets.Cutouts(Android16));
    }

    // ---- R5: the picture ----

    [Fact]
    public void APurpleStrip_IsReported_AndAPageColouredStripIsNot()
    {
        var picture = PixelGrid.Filled(100, 40, 43, 11, 152);
        var strip = new ScreenRect(0, 0, 100, 20);
        var pageColour = ((byte)244, (byte)245, (byte)247);

        var problems = EdgeColors.Judge(EdgeColors.Read(picture, strip), pageColour, "the page colour", "the status bar", 5);

        Assert.Contains(problems, problem => problem.Title.Contains("purple", StringComparison.Ordinal));
    }

    [Fact]
    public void WhiteIconsOnAWhiteStrip_CannotBeSeen()
    {
        var picture = PixelGrid.Filled(100, 40, 244, 245, 247);
        picture.Paint(10, 5, 20, 12, 255, 255, 255); // white icons on white: no contrast
        var problems = EdgeColors.Judge(EdgeColors.Read(picture, new ScreenRect(0, 0, 100, 20)), (244, 245, 247), "the page colour", "the status bar", 5);

        Assert.Contains(problems, problem => problem.Title.Contains("icons", StringComparison.Ordinal) && problem.Title.Contains("cannot be seen", StringComparison.Ordinal));
    }

    [Fact]
    public void DarkIconsOnAPageColouredStrip_AreFine()
    {
        var picture = PixelGrid.Filled(100, 40, 244, 245, 247);
        picture.Paint(10, 5, 30, 12, 20, 20, 20);

        Assert.Empty(EdgeColors.Judge(EdgeColors.Read(picture, new ScreenRect(0, 0, 100, 20)), (244, 245, 247), "the page colour", "the status bar", 5));
    }

    [Fact]
    public void InTheViewer_AWhiteStripIsNotBlack()
    {
        var picture = PixelGrid.Filled(100, 40, 255, 255, 255);
        picture.Paint(10, 5, 30, 12, 20, 20, 20);

        var problems = EdgeColors.Judge(EdgeColors.Read(picture, new ScreenRect(0, 0, 100, 20)), (0, 0, 0), "black", "the status bar", 5);

        Assert.Contains(problems, problem => problem.Title.Contains("is not black", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("rgb(244, 245, 247)", 244, 245, 247)]
    [InlineData("rgba(255, 255, 255, 1)", 255, 255, 255)]
    public void CssColours_AreRead(string text, int r, int g, int b)
    {
        Assert.Equal(((byte)r, (byte)g, (byte)b), CssColor.Parse(text));
        Assert.Null(CssColor.Parse("transparent"));
    }

    // ---- the page's answer ----

    [Fact]
    public void ThePageAnswer_IsReadIntoBoxesAndNumbers()
    {
        const string json = """
            {"viewportWidth":360,"viewportHeight":716.5,"scrollWidth":360,"clientWidth":360,"scrollY":0,"maxScrollY":1200,
             "pixelRatio":3,"htmlFontPx":16,"layer":"page",
             "boxes":[{"id":0,"kind":"Button","name":"logout","text":"Log out","left":10,"top":20,"right":170,"bottom":68,"ancestors":[],"own":true,"cut":false,"how":"","ellipsis":false,"coveredBy":""}],
             "bottomBarTop":660,"contentBottom":600,"envTop":0,"envBottom":0,"envLeft":0,"envRight":0,"safeBandHeight":0,"appTop":0,
             "bodyBackground":"rgb(244, 245, 247)","videoControls":0}
            """;

        var page = PageProbeScript.Parse(json);

        Assert.Equal(716.5, page.ViewportHeight);
        Assert.True(page.CanScroll);
        Assert.True(page.AtTop);
        var box = Assert.Single(page.Boxes);
        Assert.Equal(BoxKind.Button, box.Kind);
        Assert.Equal(48, box.Height);
    }

    [Fact]
    public void PageAnswer_WithFixedBoxAndTextHeight_IsReadRight_AndOldAnswersStillWork()
    {
        const string json = """
            {"viewportWidth":360,"viewportHeight":700,"scrollWidth":360,"clientWidth":360,"scrollY":0,"maxScrollY":0,
             "pixelRatio":3,"htmlFontPx":24,"layer":"page",
             "boxes":[{"id":0,"kind":"Tab","name":"tab-photos","text":"Photos","left":0,"top":644,"right":120,"bottom":700,"ancestors":[],"own":true,"cut":false,"how":"","ellipsis":false,"coveredBy":"","fixed":true},
                      {"id":1,"kind":"Text","name":"title","text":"Photos","left":0,"top":10,"right":50,"bottom":40,"ancestors":[],"own":true,"cut":false,"how":"","ellipsis":false,"coveredBy":""}],
             "bottomBarTop":644,"contentBottom":40,"envTop":0,"envBottom":0,"envLeft":0,"envRight":0,"safeBandHeight":0,"appTop":0,
             "bodyBackground":"rgb(244, 245, 247)","videoControls":0,"refTextHeight":18.5}
            """;

        var page = PageProbeScript.Parse(json);

        Assert.True(page.Boxes[0].Fixed);
        Assert.False(page.Boxes[1].Fixed);
        Assert.Equal(18.5, page.RefTextHeight);
        Assert.Equal(24, page.HtmlFontPx);
    }

    // ---- the report ----

    [Fact]
    public void TheSameProblemOnTwoPhones_IsOneEntryInTheReport_WithBothPhonesListed()
    {
        var report = new ScreenFitReport("Test");
        var problem = new LayoutProblem("R2", "text x is cut off", "detail");
        report.Measured("emulator", "P1", "photos-top");
        report.Measured("emulator", "P2", "photos-top");
        report.Add("emulator", "P1", "photos-top", [problem], "emulator/P1/01.png");
        report.Add("emulator", "P2", "photos-top", [problem], "emulator/P2/01.png");

        var text = report.ToMarkdown("intro");

        Assert.Equal(2, report.ProblemCount);
        Assert.Equal(1, text.Split("### 1.").Length - 1);
        Assert.DoesNotContain("### 2.", text, StringComparison.Ordinal);
        Assert.Contains("emulator / P1", text, StringComparison.Ordinal);
        Assert.Contains("emulator / P2", text, StringComparison.Ordinal);
    }
}
