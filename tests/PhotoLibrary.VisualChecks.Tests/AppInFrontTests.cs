using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Task 3.Re: the check only measures a screen when OUR app is the window in front and fills the display (no phone needed).</summary>
public sealed class AppInFrontTests
{
    private const string Package = "com.suhel.photos";

    private static string Focus(string focusTitle) => $"mCurrentFocus=Window{{b62fe58 u0 {focusTitle}}}";

    private static string Windows(string appFrame, string display = "[0,0][1080,2424]") => $$"""
          Window #3 Window{a4da1 u0 Taskbar}:
            Frames: parent=[0,0][1080,2424] display=[0,0][1080,2424] frame=[0,2361][1080,2424] last=[0,2361][1080,2424] insetsChanged=false
          Window #9 Window{47e7da3 u0 com.suhel.photos/com.suhel.photos.MainActivity}:
            mDisplayId=0 taskId=2
            Frames: parent=[0,0][1080,2424] display={{display}} frame={{appFrame}} last=[0,0][1080,2424] insetsChanged=false
          Window #10 Window{5b37d9c u0 com.google.android.apps.nexuslauncher/com.google.android.apps.nexuslauncher.NexusLauncherActivity}:
            Frames: parent=[0,0][1080,2424] display=[0,0][1080,2424] frame=[0,0][1080,2424] last=[0,0][1080,2424] insetsChanged=false
        """;

    [Fact]
    public void OurAppWithTheFocus_FillingTheDisplay_IsInFront()
    {
        var front = AppInFront.Read(Focus("com.suhel.photos/com.suhel.photos.MainActivity"), Windows("[0,0][1080,2424]"), Package);

        Assert.True(front.Ok);
        Assert.True(front.InFront);
        Assert.True(front.FillsDisplay);
    }

    [Fact]
    public void TheLauncherWithTheFocus_IsNotOurApp()
    {
        var front = AppInFront.Read(Focus("com.google.android.apps.nexuslauncher/com.google.android.apps.nexuslauncher.NexusLauncherActivity"), Windows("[0,0][1080,2424]"), Package);

        Assert.False(front.Ok);
        Assert.False(front.InFront);
        Assert.Contains("nexuslauncher", front.Detail);
    }

    [Fact]
    public void AnotherAppsNotRespondingBox_IsNotOurApp()
    {
        var front = AppInFront.Read(Focus("Application Not Responding: com.android.systemui"), Windows("[0,0][1080,2424]"), Package);

        Assert.False(front.InFront);
    }

    [Fact]
    public void OurWindowThatEndsAboveTheBottom_DoesNotFillTheDisplay_AlthoughItHasTheFocus()
    {
        // The launcher's dock shows under an app window that stops at y = 2361: the colours down there are not the app's.
        var front = AppInFront.Read(Focus("com.suhel.photos/com.suhel.photos.MainActivity"), Windows("[0,0][1080,2361]"), Package);

        Assert.True(front.InFront);
        Assert.False(front.FillsDisplay);
        Assert.False(front.Ok);
        Assert.Contains("[0,0][1080,2361]", front.Detail.Replace("Left = 0, Top = 0, Right = 1080, Bottom = 2361", "[0,0][1080,2361]"), StringComparison.Ordinal);
    }

    [Fact]
    public void AFewPixelsOfDifference_AreStillFilling()
    {
        var front = AppInFront.Read(Focus("com.suhel.photos/com.suhel.photos.MainActivity"), Windows("[0,0][1080,2423]"), Package);

        Assert.True(front.FillsDisplay);
    }

    [Fact]
    public void WhenOurWindowIsNotListed_ItIsNotInFront()
    {
        var front = AppInFront.Read("mCurrentFocus=Window{1 u0 com.android.launcher/Home}", "", Package);

        Assert.False(front.Ok);
        Assert.Contains("not listed", front.Detail);
    }

    [Fact]
    public void WithoutAnyFocusLine_NothingIsInFront()
    {
        Assert.False(AppInFront.Read("", "", Package).InFront);
    }

    [Fact]
    public void AWindowOfAnotherPackageWithASimilarName_IsNotOurApp()
    {
        var front = AppInFront.Read(Focus("com.suhel.photos.other/com.suhel.photos.other.Main"), Windows("[0,0][1080,2424]"), Package);

        Assert.False(front.InFront);
    }

    [Fact]
    public void AScreenThatIsBlackEverywhere_IsBlank()
    {
        Assert.True(AppInFront.IsBlank(PixelGrid.Filled(1080, 2400, 0, 0, 0)));
    }

    [Fact]
    public void APageColourScreen_IsNotBlank()
    {
        Assert.False(AppInFront.IsBlank(PixelGrid.Filled(1080, 2400, 244, 245, 247)));
    }

    [Fact]
    public void ABlackScreenWithAFewIcons_IsNotBlank()
    {
        // The photo viewer: black, with a photo or a bar on it.
        var grid = PixelGrid.Filled(1080, 2400, 0, 0, 0);
        grid.Paint(0, 600, 1080, 1100, 120, 160, 90);

        Assert.False(AppInFront.IsBlank(grid));
    }
}
