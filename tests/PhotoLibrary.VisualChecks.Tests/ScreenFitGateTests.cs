using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Task 3.Rc-1: the weaknesses of check 3.R found in 3.Rb, fixed so the check can be trusted as a gate. The Android text below is copied
/// from the real Android 16 emulator (PL_Pixel9_API36) and the Oppo (Android 13), shortened to the lines that matter.
/// </summary>
public sealed class ScreenFitGateTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pl-3rc1-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static PageBox Box(int id, BoxKind kind, string name, double left, double top, double right, double bottom, string text = "", bool focused = false, bool submit = false) =>
        new(id, kind, name, text, left, top, right, bottom, [], Focused: focused, SubmitOfFocused: submit);

    private static PageProbe Page(IReadOnlyList<PageBox> boxes, double width = 360, double height = 700, double ratio = 3, DialogBox? dialog = null, bool hasFocused = false) =>
        new(width, height, width, width, 0, 0, ratio, 16, dialog is null ? "page" : "dialog", boxes, 0, 0, 0, 0, 0, 0, 0, 0, "rgb(244, 245, 247)", 0, 0, dialog, hasFocused);

    // =================================================================================================================
    // 1. one check at a time, and never delete a folder that a running check uses
    // =================================================================================================================

    [Fact]
    public void ASecondCheck_CannotTakeTheLock_AndIsToldWhoIsRunning()
    {
        var file = Path.Combine(_folder, "check.lock");

        using (var first = CheckLock.TryTake(file, "3.R", out _))
        {
            Assert.NotNull(first);
            Assert.True(CheckLock.IsHeld(file));

            var second = CheckLock.TryTake(file, "3.R-web", out var holder);

            Assert.Null(second);
            Assert.Contains("check 3.R,", holder, StringComparison.Ordinal);
            Assert.Contains($"process {Environment.ProcessId}", holder, StringComparison.Ordinal);
            Assert.Contains("did not start", CheckLock.RefusalMessage("3.R-web", holder), StringComparison.Ordinal);
        }

        // The first check ended: the lock is free again, though the file is still there.
        Assert.False(CheckLock.IsHeld(file));
        using var next = CheckLock.TryTake(file, "3.R-web", out _);
        Assert.NotNull(next);
    }

    [Fact]
    public void AStartingCheck_NeverDeletesTheFolderOfACheckThatStillRuns()
    {
        var parent = Path.Combine(_folder, StorageCopy.ParentFolderName);
        var running = StorageCopy.CreateEmpty(parent, StorageCopy.PrefixOfCheck3R);
        File.WriteAllText(Path.Combine(running.StorageRoot, "library.db"), "the running check's library");

        Assert.True(StorageCopy.IsInUse(running.Folder));
        Assert.Empty(StorageCopy.FindLeftovers(parent));
        Assert.Equal(0, StorageCopy.DeleteLeftovers(parent));
        Assert.True(File.Exists(Path.Combine(running.StorageRoot, "library.db")));

        // Its own clean-up still works.
        Assert.True(running.Delete());
        Assert.False(Directory.Exists(running.Folder));
    }

    [Fact]
    public void TheFolderOfACrashedRun_IsStillCleanedUp_AlsoOneFromAnOlderBuildWithoutTheMark()
    {
        var parent = Path.Combine(_folder, StorageCopy.ParentFolderName);
        var crashed = StorageCopy.CreateEmpty(parent, StorageCopy.PrefixOfCheck34);
        crashed.LetGoAsIfTheRunEnded();
        var old = Path.Combine(parent, StorageCopy.PrefixOfCheck33 + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(old); // no in-use mark at all

        Assert.Equal(2, StorageCopy.DeleteLeftovers(parent));
        Assert.False(Directory.Exists(crashed.Folder));
        Assert.False(Directory.Exists(old));
    }

    // =================================================================================================================
    // 2. the keyboard on Android 16
    // =================================================================================================================

    private const string Android16Keyboard = """
        InsetsSource id=3 type=ime frame=[0,1541][1080,2424] visibleFrame=[0,1541][1080,2424] visible=true flags=
        sideHint=BOTTOM boundingRects=null
        """;

    private const string Android16KeyboardHidden = """
        InsetsSource id=3 type=ime frame=[0,0][0,0] visibleFrame=[0,0][0,0] visible=false flags= sideHint=BOTTOM
        """;

    [Fact]
    public void TheKeyboardOfAndroid16_IsFound_ThoughItsLineHasAVisibleFrame()
    {
        Assert.Equal(new ScreenRect(0, 1541, 1080, 2424), ScreenInsets.Keyboard(Android16Keyboard));
        Assert.Null(ScreenInsets.Keyboard(Android16KeyboardHidden));
    }

    [Fact]
    public void WhenTheVisibleFrameIsSmallerThanTheFrame_TheVisiblePartCounts()
    {
        const string text = "InsetsSource id=3 type=ime frame=[0,1400][1080,2424] visibleFrame=[0,1600][1080,2424] visible=true";

        Assert.Equal(new ScreenRect(0, 1600, 1080, 2424), ScreenInsets.Keyboard(text));
    }

    // =================================================================================================================
    // 3. on its side, the width the frame really leaves
    // =================================================================================================================

    // The emulator as P7 (720x1600 at 320 dpi, on its side): the Pixel 9's camera is on the left and takes 94 px.
    private const string P7OnTheEmulator = """
        mDisplayCutout=DisplayCutout{insets=Rect(94, 0 - 0, 0) waterfall=Insets{left=0, top=0, right=0, bottom=0} boundingRect={Bounds=[Rect(0, 327 - 94, 400), Rect(0, 0 - 0, 0), Rect(0, 0 - 0, 0), Rect(0, 0 - 0, 0)]} cutoutPathParserInfo={x}}
        InsetsSource id=ec770001 type=navigationBars frame=[0,672][1600,720] visible=true flags=SUPPRESS_SCRIM|ANIMATE_RESIZING sideHint=BOTTOM boundingRects=null
        InsetsSource id=5d000000 type=statusBars frame=[0,0][1600,104] visible=true flags= sideHint=TOP boundingRects=null
        """;

    [Fact]
    public void OnItsSide_TheCameraRoomIsTakenFromTheWidth_SoP7Is753DpWide()
    {
        var room = ScreenInsets.SideRoom(P7OnTheEmulator, 1600);

        Assert.Equal((94, 0), room);
        Assert.Equal(753, LayoutRules.ExpectedPageWidth(1600, 320, room));
    }

    [Fact]
    public void A3ButtonBarOnTheRightSide_IsTakenFromTheWidthToo_ButABarAtTheBottomIsNot()
    {
        const string text = """
            mDisplayCutout=DisplayCutout{insets=Rect(94, 0 - 0, 0) waterfall=Insets{left=0, top=0, right=0, bottom=0}}
            InsetsSource id=1 type=navigationBars frame=[1504,0][1600,720] visible=true sideHint=RIGHT
            """;

        Assert.Equal((94, 96), ScreenInsets.SideRoom(text, 1600));
        Assert.Equal(0, ScreenInsets.SideRoom(P7OnTheEmulator, 1600).Right);
    }

    [Fact]
    public void UprightWithTheCameraAtTheTop_NothingIsTakenFromTheWidth()
    {
        const string text = "mDisplayCutout=DisplayCutout{insets=Rect(0, 118 - 0, 0) waterfall=Insets{left=0, top=0, right=0, bottom=0}}";

        Assert.Equal(360, LayoutRules.ExpectedPageWidth(1080, 480, ScreenInsets.SideRoom(text, 1080)));
    }

    // =================================================================================================================
    // 4. the real rotation
    // =================================================================================================================

    // The emulator as P8 while the home screen was in front: the lock says "on its side", the display is upright, and the motion sensor's
    // own guess (mCurrentRotation) says upright too. Only mRotation is the screen.
    private const string DisplayRotationBlock = """
          DisplayRotation
            mCurrentAppOrientation=SCREEN_ORIENTATION_NOSENSOR
            mLastOrientation=5
            mRotation=0 mDeferredRotationPauseCount=0
            mLandscapeRotation=ROTATION_90 mSeascapeRotation=ROTATION_270
            WindowOrientationListener
              mEnabled=true
              mCurrentRotation=ROTATION_90
        """;

    [Fact]
    public void TheWayTheScreenReallyStands_IsTheDisplaysRotation_NotTheSensorsGuess()
    {
        Assert.Equal(0, ScreenInsets.CurrentRotation(DisplayRotationBlock));
        Assert.Equal(1, ScreenInsets.CurrentRotation(DisplayRotationBlock.Replace("mRotation=0 ", "mRotation=1 ", StringComparison.Ordinal)));
        Assert.Equal(3, ScreenInsets.CurrentRotation("    mRotation=3 mDeferredRotationPauseCount=0\n"));
    }

    [Fact]
    public void ARotationThatCannotBeRead_IsNull_NotUpright()
    {
        Assert.Null(ScreenInsets.CurrentRotation("mDisplayRotation=ROTATION_90 mCurrentRotation=ROTATION_90 but no display rotation line"));
    }

    [Fact]
    public void ATurnThatDidNotHappen_SaysSoInPlainWords()
    {
        Assert.Equal("turned", new RotationResult(true, 1, 1).Describe());
        Assert.Equal("turned on try 2", new RotationResult(true, 2, 1).Describe());
        Assert.Contains("did NOT turn after 3 tries (the screen stands at 90 degrees)", new RotationResult(false, 3, 1).Describe(), StringComparison.Ordinal);
    }

    // =================================================================================================================
    // 5. only the variants that are asked for
    // =================================================================================================================

    [Fact]
    public void NamedVariants_RunAlone_AndTheWordVariantsRunsThemAll()
    {
        var some = DeviceProfiles.VariantsWanted("camera-double,camera-tall,nav-3-buttons,nav-gestures");

        Assert.Equal(["camera-double", "camera-tall", "nav-3-buttons", "nav-gestures"], some.Select(variant => variant.Name));
        Assert.Empty(DeviceProfiles.Only(DeviceProfiles.EmulatorList, "camera-double,camera-tall"));
        Assert.Equal(6, DeviceProfiles.VariantsWanted("P7,variants").Count);
        Assert.Equal(6, DeviceProfiles.VariantsWanted(null).Count);
        Assert.Empty(DeviceProfiles.VariantsWanted("P7,P8"));
    }

    // =================================================================================================================
    // 6. the false alarm of 1 dp rounding
    // =================================================================================================================

    [Fact]
    public void ATabThatReachesOneDpIntoTheNavigationBar_AtPixelRatio3Point5_IsRounding_NotAProblem()
    {
        // P6: 1440x3120 at 560 dpi = pixel ratio 3.5. The page is 862.86 dp high; the navigation bar starts 3 px above the page's end.
        var webView = new ScreenRect(0, 147, 1440, 3167);
        var navigation = new ScreenRect(0, 3164, 1440, 3120 + 100);
        var page = Page([Box(1, BoxKind.Tab, "tab-photos", 0, 806, 120, 862.86, "Photos")], width: 411.43, height: 862.86, ratio: 3.5);

        Assert.Empty(LayoutRules.UnderBars(page, webView, 3.5, null, navigation, []));
    }

    [Fact]
    public void ATabThatIsTwoDpUnderTheNavigationBar_IsStillReported()
    {
        var webView = new ScreenRect(0, 147, 1440, 3167);
        var navigation = new ScreenRect(0, 3160, 1440, 3220);
        var page = Page([Box(1, BoxKind.Tab, "tab-photos", 0, 806, 120, 862.86, "Photos")], width: 411.43, height: 862.86, ratio: 3.5);

        Assert.Single(LayoutRules.UnderBars(page, webView, 3.5, null, navigation, []));
    }

    // =================================================================================================================
    // 7. the new rules: a dialog taller than the screen, the side band, the focused field and its button
    // =================================================================================================================

    [Fact]
    public void ADialogTallerThanTheScreen_WithItsTitleOutOfSight_IsReported()
    {
        var dialog = new DialogBox(8, 312, 420, 296, ["confirm-title \"Move to trash?\""]);
        var page = Page([], width: 569, height: 320, dialog: dialog);

        var problem = Assert.Single(LayoutRules.DialogFits(page));

        Assert.Equal("R9", problem.Rule);
        Assert.Contains("420 dp for 296 dp of room", problem.Detail, StringComparison.Ordinal);
        Assert.Contains("Move to trash?", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ADialogThatFits_IsFine_AndAPageWithoutADialogToo()
    {
        Assert.Empty(LayoutRules.DialogFits(Page([], dialog: new DialogBox(200, 420, 220, 220, []))));
        Assert.Empty(LayoutRules.DialogFits(Page([])));
    }

    [Fact]
    public void ADialogThatReachesBelowTheWindow_IsReportedEvenWhenItDoesNotScroll()
    {
        Assert.Single(LayoutRules.DialogFits(Page([], height: 320, dialog: new DialogBox(100, 380, 280, 280, []))));
    }

    [Fact]
    public void TheSideBands_AreTheRoomBesideThePage_ButNotWhereTheNavigationBarStands()
    {
        var webView = new ScreenRect(94, 104, 1600, 672);

        var bands = EdgeColors.SideBands(webView, 1600, new ScreenRect(0, 672, 1600, 720));
        var band = Assert.Single(bands);
        Assert.Equal(new ScreenRect(0, 104, 94, 672), band.Band);

        var withBarOnTheRight = EdgeColors.SideBands(new ScreenRect(94, 104, 1504, 720), 1600, new ScreenRect(1504, 0, 1600, 720));
        Assert.Single(withBarOnTheRight); // only the camera band; the 3-button bar is judged as the navigation bar
        Assert.Empty(EdgeColors.SideBands(new ScreenRect(0, 104, 1600, 672), 1600, null)); // upright: no band
    }

    [Fact]
    public void AWhiteSideBandBesideTheBlackViewer_IsReported()
    {
        var picture = PixelGrid.Filled(1600, 720, 0, 0, 0);
        picture.Paint(0, 104, 94, 672, 252, 252, 252);

        var reading = EdgeColors.Read(picture, new ScreenRect(0, 104, 94, 672));
        var problems = EdgeColors.Judge(reading, (0, 0, 0), "black", "the band on the left of the page", minIconPixels: 0);

        var problem = Assert.Single(problems);
        Assert.Equal("R5", problem.Rule);
    }

    [Fact]
    public void FaintNavigationIcons_AreAPhoneControlledWarning_NotAFailure()
    {
        // ColorOS: black strip (the app's colour is right), its three buttons in a fixed mid-grey, luma 92 of 255 = 0.34 apart: under 0.35.
        var picture = PixelGrid.Filled(1080, 2400, 4, 4, 4);
        var strip = new ScreenRect(0, 2250, 1080, 2400);
        picture.Paint(200, 2300, 360, 2340, 92, 92, 92);
        picture.Paint(500, 2300, 560, 2340, 92, 92, 92);
        var reading = EdgeColors.Read(picture, strip);
        var judged = EdgeColors.Judge(reading, (0, 0, 0), "black", "the navigation bar", minIconPixels: 20);
        Assert.Contains(judged, p => p.Title.StartsWith("The icons on", StringComparison.Ordinal)); // the 0.35 limit itself is unchanged

        var (failures, warnings) = EdgeColors.SplitPhoneControlled(judged, reading, 20);

        Assert.Empty(failures);
        var warning = Assert.Single(warnings);
        Assert.Contains("phone-controlled", warning.Title);
    }

    [Fact]
    public void NavigationIconsThatAreNotDrawnAtAll_OrAStripOfTheWrongColour_StayFailures()
    {
        var strip = new ScreenRect(0, 2250, 1080, 2400);

        var empty = PixelGrid.Filled(1080, 2400, 4, 4, 4);
        var emptyReading = EdgeColors.Read(empty, strip);
        var (failuresNoIcons, warningsNoIcons) = EdgeColors.SplitPhoneControlled(
            EdgeColors.Judge(emptyReading, (0, 0, 0), "black", "the navigation bar", 20), emptyReading, 20);
        Assert.Single(failuresNoIcons);
        Assert.Empty(warningsNoIcons);

        var white = PixelGrid.Filled(1080, 2400, 252, 252, 252);
        white.Paint(200, 2300, 360, 2340, 120, 120, 120);
        var whiteReading = EdgeColors.Read(white, strip);
        var (failuresWrongColour, warningsWrongColour) = EdgeColors.SplitPhoneControlled(
            EdgeColors.Judge(whiteReading, (0, 0, 0), "black", "the navigation bar", 20), whiteReading, 20);
        Assert.NotEmpty(failuresWrongColour);
        Assert.Empty(warningsWrongColour);
    }

    [Fact]
    public void StatusBarIcons_KeepTheStrictLimit()
    {
        // The status bar is the app's to colour: strong icons pass, none fail; only the navigation bar is split (EdgeColors.SplitPhoneControlled is not used for it).
        var picture = PixelGrid.Filled(1080, 2400, 4, 4, 4);
        picture.Paint(200, 40, 360, 80, 255, 255, 255);
        var good = EdgeColors.Judge(EdgeColors.Read(picture, new ScreenRect(0, 0, 1080, 130)), (0, 0, 0), "black", "the status bar", 20);
        Assert.Empty(good);

        var none = EdgeColors.Judge(EdgeColors.Read(PixelGrid.Filled(1080, 2400, 4, 4, 4), new ScreenRect(0, 0, 1080, 130)), (0, 0, 0), "black", "the status bar", 20);
        Assert.Single(none);
    }

    [Fact]
    public void TheFocusedFieldUnderTheKeyboard_IsReported()
    {
        // Android 16: the WebView keeps its size (0,142 to 2361 px) and the keyboard lies over the page from 1541 px.
        var webView = new ScreenRect(0, 142, 1080, 2361);
        var keyboard = new ScreenRect(0, 1541, 1080, 2424);
        var page = Page([Box(1, BoxKind.Field, "login-password", 16, 500, 344, 548, focused: true)]); // 1642 to 1786 px

        var problem = Assert.Single(LayoutRules.FocusedFieldVisible(page, webView, keyboard, "login-keyboard"));

        Assert.Equal("R6", problem.Rule);
        Assert.Contains("The field you type in", problem.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFocusedFieldAboveTheKeyboard_IsFine()
    {
        var page = Page([Box(1, BoxKind.Field, "server-address", 16, 130, 344, 178, focused: true)]);

        Assert.Empty(LayoutRules.FocusedFieldVisible(page, new ScreenRect(0, 142, 1080, 2361), new ScreenRect(0, 1541, 1080, 2424), "connect-keyboard"));
    }

    [Fact]
    public void AFocusedFieldScrolledOutOfSight_OrNoFocusAtAll_IsReported()
    {
        var webView = new ScreenRect(0, 142, 1080, 2361);
        var keyboard = new ScreenRect(0, 1541, 1080, 2424);

        var above = Page([Box(1, BoxKind.Field, "login-user-name", 16, -60, 344, -12, focused: true)]);
        Assert.Contains("not on the screen", Assert.Single(LayoutRules.FocusedFieldVisible(above, webView, keyboard, "login-keyboard")).Title, StringComparison.Ordinal);

        Assert.Single(LayoutRules.FocusedFieldVisible(Page([]), webView, keyboard, "login-keyboard"));
    }

    [Fact]
    public void TheButtonOfTheFormThatStaysUnderTheKeyboard_AtTheEndOfThePage_IsReported()
    {
        var webView = new ScreenRect(0, 142, 1080, 2361);
        var keyboard = new ScreenRect(0, 1541, 1080, 2424);
        var hidden = Page([Box(1, BoxKind.Button, "button", 16, 600, 344, 648, "Log in", submit: true), Box(2, BoxKind.Button, "change-server", 16, 100, 344, 148, "Change server")]);
        var reachable = Page([Box(1, BoxKind.Button, "button", 16, 300, 344, 348, "Log in", submit: true)]);

        var problem = Assert.Single(LayoutRules.SubmitReachable(hidden, webView, keyboard, "login-keyboard"));
        Assert.Contains("stays under the keyboard", problem.Title, StringComparison.Ordinal);
        Assert.Empty(LayoutRules.SubmitReachable(reachable, webView, keyboard, "login-keyboard"));
    }

    // =================================================================================================================
    // another app's "isn't responding" box over the app (seen on the emulator after a navigation switch)
    // =================================================================================================================

    [Fact]
    public void TheHomeScreensNotRespondingBox_IsFound_AndItsWaitButtonToo()
    {
        const string focus = "  mCurrentFocus=Window{c5baf70 u0 Application Not Responding: com.google.android.apps.nexuslauncher}\n  mFocusedApp=ActivityRecord{18215548 u0 com.suhel.photos/.MainActivity t116}";
        const string screen = """
            <node index="1" text="Close app" resource-id="android:id/aerr_close" class="android.widget.Button" bounds="[70,1300][1010,1420]" />
            <node index="2" text="Wait" resource-id="android:id/aerr_wait" class="android.widget.Button" package="android" bounds="[70,1420][1010,1540]" />
            """;

        Assert.Equal("com.google.android.apps.nexuslauncher", SystemDialogs.NotRespondingPackage(focus));
        Assert.Equal((540, 1480), SystemDialogs.WaitButton(screen));
    }

    [Fact]
    public void WithOurAppInFront_ThereIsNoBoxToClose()
    {
        Assert.Null(SystemDialogs.NotRespondingPackage("  mCurrentFocus=Window{7c9a5f6 u0 com.suhel.photos/com.suhel.photos.MainActivity}"));
        Assert.Null(SystemDialogs.WaitButton("<node text=\"Connect\" resource-id=\"\" bounds=\"[42,892][1042,1024]\" />"));
    }

    // =================================================================================================================
    // the page probe gives the new numbers back
    // =================================================================================================================

    [Fact]
    public void TheProbeAnswer_CarriesTheDialog_TheFocusedFieldAndItsButton()
    {
        const string json = """
            {"viewportWidth":569,"viewportHeight":320,"scrollWidth":569,"clientWidth":569,"scrollY":0,"maxScrollY":0,"pixelRatio":2,"htmlFontPx":16,
             "layer":"dialog","boxes":[
               {"id":0,"kind":"Field","name":"login-user-name","text":"","left":16,"top":100,"right":300,"bottom":148,"ancestors":[],"own":true,"cut":false,"how":"","ellipsis":false,"coveredBy":"","fixed":false,"focused":true,"submitOfFocused":false},
               {"id":1,"kind":"Button","name":"button","text":"Log in","left":16,"top":200,"right":300,"bottom":248,"ancestors":[],"own":true,"cut":false,"how":"","ellipsis":false,"coveredBy":"","fixed":false,"focused":false,"submitOfFocused":true}],
             "bottomBarTop":0,"contentBottom":248,"envTop":0,"envBottom":0,"envLeft":0,"envRight":0,"safeBandHeight":0,"appTop":0,
             "bodyBackground":"rgb(244, 245, 247)","videoControls":0,"refTextHeight":18,
             "dialog":{"top":-20,"bottom":340,"scrollHeight":400,"clientHeight":360,"outOfSight":["confirm-title \"Delete forever?\""]},
             "hasFocusedField":true}
            """;

        var probe = PageProbeScript.Parse(json);

        Assert.True(probe.Boxes[0].Focused);
        Assert.True(probe.Boxes[1].SubmitOfFocused);
        Assert.True(probe.HasFocusedField);
        Assert.NotNull(probe.Dialog);
        Assert.Equal(["confirm-title \"Delete forever?\""], probe.Dialog!.OutOfSight);
        Assert.Single(LayoutRules.DialogFits(probe));
    }

    [Fact]
    public void AnOldProbeAnswerWithoutTheNewNumbers_IsStillRead()
    {
        const string json = """
            {"viewportWidth":360,"viewportHeight":700,"scrollWidth":360,"clientWidth":360,"scrollY":0,"maxScrollY":0,"pixelRatio":3,"htmlFontPx":16,
             "layer":"page","boxes":[],"bottomBarTop":0,"contentBottom":0,"envTop":0,"envBottom":0,"envLeft":0,"envRight":0,"safeBandHeight":0,"appTop":0,
             "bodyBackground":"rgb(244, 245, 247)","videoControls":0,"dialog":null}
            """;

        var probe = PageProbeScript.Parse(json);

        Assert.Null(probe.Dialog);
        Assert.False(probe.HasFocusedField);
    }

    [Fact]
    public void TheProbeScript_JudgesTextThatHidesItsOwnOverflow_OnlyAsFarAsItsOwnBox()
    {
        // The viewer title ends in "..." on purpose: its text range is wider than the viewer, but the title cuts it itself (3.Rb false alarm).
        Assert.Contains("const tl = hideX ? Math.max(tr.left, rect.left) : tr.left", PageProbeScript.Script, StringComparison.Ordinal);
        Assert.Contains("const tt = hideY ? Math.max(tr.top, rect.top) : tr.top", PageProbeScript.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheProbeScript_DoesNotCallABoxThatScrollsOnPurpose_CutOff()
    {
        // Task 3.Rd: the question's message scrolls inside the dialog when the window is low; its text is taller than its box by design.
        Assert.Contains("const scrollsY = cs.overflowY === 'auto' || cs.overflowY === 'scroll'", PageProbeScript.Script, StringComparison.Ordinal);
        Assert.Contains("!scrollsY && tr.height > rect.height + 2", PageProbeScript.Script, StringComparison.Ordinal);
    }
}
