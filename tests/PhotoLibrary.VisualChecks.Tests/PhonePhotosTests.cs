using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The small pieces of the phone check 3.3 that need no phone: swipes, the Back key, finding a downloaded file, the list of checks.</summary>
public sealed class PhonePhotosTests
{
    [Fact]
    public void SwipeArguments_AreBuilt()
    {
        var arguments = PhoneInput.SwipeArguments(540, 1800, 540, 600, 120);

        Assert.Equal(["shell", "input", "swipe", "540", "1800", "540", "600", "120"], arguments);
    }

    [Theory]
    [InlineData("DOWN")]
    [InlineData("MOVE")]
    [InlineData("UP")]
    public void HeldFingerSteps_AreBuilt(string action)
    {
        // A finger that stays on the screen between two calls (task 3.3e): the page can be looked at while it is down.
        var arguments = PhoneInput.MotionEventArguments(action, 756, 1190);

        Assert.Equal(["shell", "input", "motionevent", action, "756", "1190"], arguments);
    }

    [Fact]
    public void ArrowKeys_AreAndroidKeyCodes21And22()
    {
        // The d-pad keys of a keyboard connected to the phone: the page sees them as the Left and Right arrow keys.
        Assert.Equal(21, PhoneInput.DpadLeftKeyCode);
        Assert.Equal(22, PhoneInput.DpadRightKeyCode);
        Assert.Equal(["shell", "input", "keyevent", "22"], PhoneInput.KeyEventArguments(PhoneInput.DpadRightKeyCode));
    }

    [Fact]
    public void BackKey_IsKeyCode4()
    {
        // Key code 4 is Android's KEYCODE_BACK: the same key event the phone's Back button sends.
        Assert.Equal(4, PhoneInput.BackKeyCode);
        Assert.Equal(["shell", "input", "keyevent", "4"], PhoneInput.BackKeyArguments);
    }

    [Fact]
    public void DownloadedFile_IsFoundInTheFolderList()
    {
        const string Listing =
            "total 1234\n" +
            "-rw-rw---- 1 u0_a287 media_rw   378657 2026-12-07 10:11 IMG_4650.JPG\n" +
            "-rw-rw---- 1 u0_a287 media_rw       12 2026-12-07 10:12 my holiday photo.jpg\n" +
            "drwxrwx--- 2 u0_a287 media_rw     4096 2026-12-01 09:00 Old stuff\n";

        Assert.Equal(("IMG_4650.JPG", 378657L), PhoneInput.FindFile(Listing, "IMG_4650.JPG"));
        Assert.Equal(("my holiday photo.jpg", 12L), PhoneInput.FindFile(Listing, "my holiday photo.jpg")); // a name with spaces
        Assert.Null(PhoneInput.FindFile(Listing, "IMG_4651.JPG")); // not there
        Assert.Null(PhoneInput.FindFile(Listing, "4650.JPG")); // only the whole name counts
        Assert.Null(PhoneInput.FindFile("", "IMG_4650.JPG"));
    }

    [Fact]
    public void CheckList_Has33()
    {
        var check = Assert.Single(CheckList.All, check => check.Name == "3.3");

        Assert.True(check.NeedsLogin); // it reads the dev library over the dev server
    }

    [Fact]
    public void TheFolderOfCheck33_IsOneOfOurTempFolders()
    {
        Assert.Contains(StorageCopy.PrefixOfCheck33, StorageCopy.KnownPrefixes);
    }
}
