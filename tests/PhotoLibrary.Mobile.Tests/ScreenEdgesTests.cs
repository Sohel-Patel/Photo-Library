using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.Rc-2: the screen edges. MAUI keeps the frame (Plan A), the app colours what shows in the strips, and the page adds no room of
/// its own. These tests read the app's files as text (no phone needed); the real look is checked by check 3.R on the phones.
/// </summary>
public class ScreenEdgesTests
{
    private static string AppCss() => MobileProjectFiles.Read("wwwroot", "app.css");

    private static string SharedCss() => File.ReadAllText(Path.Combine(MobileProjectFiles.Folder, "..", "PhotoLibrary.UI", "wwwroot", "css", "photolibrary.css"));

    [Fact]
    public void AppSheet_HasNoEnvSafeAreaRule()
    {
        // MAUI already keeps the page inside the bars; a second gap from env() would make a double gap on newer Android.
        Assert.DoesNotContain("env(", AppCss());
    }

    [Fact]
    public void AppSheet_SetsTheFourSafeValuesToZero()
    {
        var css = AppCss();

        foreach (var side in new[] { "top", "right", "bottom", "left" })
        {
            Assert.Matches($@"--safe-{side}:\s*0px;", css);
        }
    }

    [Fact]
    public void AppSheet_HasNoPurpleStatusBarColour()
    {
        Assert.DoesNotContain("maui-status-bar-safe-area-background", AppCss());
        Assert.DoesNotContain("#2b0b98", AppCss(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StartPage_HasNoStatusBarSafeAreaElement()
    {
        Assert.DoesNotContain("status-bar-safe-area", MobileProjectFiles.Read("wwwroot", "index.html"));
        Assert.DoesNotContain("status-bar-safe-area", AppCss());
    }

    [Fact]
    public void SharedSheet_UsesEnvOnlyToDefineTheSafeValues()
    {
        // Every other rule says var(--safe-top) and so on, so the phone app can turn the room off in one place.
        var lines = SharedCss().Split('\n').Where(l => l.Contains("env(", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();

        Assert.Equal(4, lines.Count);
        Assert.All(lines, line => Assert.Matches(@"^--safe-(top|right|bottom|left):\s*env\(safe-area-inset-", line));
    }

    [Fact]
    public void MainPage_StillKeepsTheFrame()
    {
        Assert.Contains("SafeAreaEdges=\"Container\"", MobileProjectFiles.Read("MainPage.xaml"));
    }

    [Fact]
    public void EdgeColourOfThePages_IsTheColourOfThePageBackground()
    {
        var code = MobileProjectFiles.Read("Platforms", "Android", "ScreenEdges.cs");
        var colour = Regex.Match(code, "PageColor = \"(#[0-9a-fA-F]{6})\"").Groups[1].Value;
        var background = Regex.Match(SharedCss(), @"--bg:\s*(#[0-9a-fA-F]{6});").Groups[1].Value;

        Assert.NotEmpty(colour);
        Assert.Equal(background, colour, ignoreCase: true);
    }

    [Fact]
    public void ScreenEdges_AreBlackWithLightIconsWhileTheViewerIsOpen()
    {
        var code = MobileProjectFiles.Read("Platforms", "Android", "ScreenEdges.cs");

        Assert.Contains("viewerOpen ? AndroidColor.Black", code);
        Assert.Contains("AppearanceLightStatusBars = !viewerOpen", code);
        Assert.Contains("AppearanceLightNavigationBars = !viewerOpen", code);
        Assert.Contains("SetBackgroundDrawable", code); // the strips and the band beside the page on its side
        Assert.Contains("SetStatusBarColor", code); // Android below 15 has its own bar colour (the theme's purple)
        Assert.Contains("SetNavigationBarColor", code);
        Assert.Contains("LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges", code); // the camera side is not left black
    }

    [Fact]
    public void TheBarIconColours_AreCheckedAfterEveryLayout_AndPutRightWhenAndroidResetsThem()
    {
        // Task 3.8e: on a small tablet on its side the navigation pill came back light on the light page (check 3.R, P9L and P10L).
        var code = MobileProjectFiles.Read("Platforms", "Android", "ScreenEdges.cs");
        var activity = MobileProjectFiles.Read("Platforms", "Android", "MainActivity.cs");

        Assert.Contains("GlobalLayout", code);
        Assert.Contains("IconsAreRight", code);
        Assert.Contains("AppearanceLightNavigationBars == !viewerOpen", code);
        Assert.Contains("GlobalLayout -= OnLayout", code); // and it stops when the activity ends
        Assert.Contains("OnConfigurationChanged", activity);
        Assert.Contains("OnWindowFocusChanged", activity);
    }

    [Fact]
    public void MainActivity_GivesTheKeyboardItsRoom_AtStart()
    {
        // Task 3.Rd (R6): on Android 15+ the window does not shrink for the keyboard, so the app does it.
        Assert.Contains("KeyboardRoom.Attach(this)", MobileProjectFiles.Read("Platforms", "Android", "MainActivity.cs"));
    }

    [Fact]
    public void KeyboardRoom_PadsTheContentByTheKeyboard_WithoutCountingTheNavigationBarTwice()
    {
        var code = MobileProjectFiles.Read("Platforms", "Android", "KeyboardRoom.cs");

        Assert.Contains("WindowInsetsCompat.Type.Ime()", code);
        Assert.Contains("Math.Max(0, keyboardBottom - barsBottom)", code); // MAUI's frame already keeps the page out of the bars
        Assert.Contains("Android.Resource.Id.Content", code);
        Assert.Contains("return insets;", code); // passed on unchanged: MAUI's own frame still gets them
    }

    [Fact]
    public void TheWebView_HasThePageColourFromTheFirstFrame()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("BlazorWebViewMapper.AppendToMapping", program);
        Assert.Contains("SetBackgroundColor(Android.Graphics.Color.ParseColor(ScreenEdges.PageColor))", program);
    }

    [Fact]
    public void MainActivity_ColoursTheEdgesAtStartAndWhenTheViewerChanges()
    {
        var activity = MobileProjectFiles.Read("Platforms", "Android", "MainActivity.cs");

        Assert.Contains("ScreenEdges.Follow(this, controller)", activity);
        Assert.Contains("ScreenEdges.Reapply", activity);
    }
}
