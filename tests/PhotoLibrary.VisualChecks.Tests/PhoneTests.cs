using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The phone check (3.1) talks to a real phone, but the reading of adb's answers is plain logic: these tests use made-up answers.</summary>
public sealed class PhoneTests
{
    [Fact]
    public void OnePhone_IsFound()
    {
        var found = Adb.TryPickPhone("List of devices attached\nRZCW91QNKTR\tdevice\n\n", out var serial, out _);

        Assert.True(found);
        Assert.Equal("RZCW91QNKTR", serial);
    }

    [Fact]
    public void AdbStartingItself_IsNotAPhone()
    {
        var found = Adb.TryPickPhone("* daemon not running; starting now at tcp:5037\n* daemon started successfully\nList of devices attached\nABC123\tdevice\n", out var serial, out _);

        Assert.True(found);
        Assert.Equal("ABC123", serial);
    }

    [Fact]
    public void NoPhone_SaysConnectThePhone()
    {
        var found = Adb.TryPickPhone("List of devices attached\n\n", out _, out var error);

        Assert.False(found);
        Assert.Contains("Connect the phone", error);
    }

    [Fact]
    public void TwoPhones_SaysNameOneWithDevice()
    {
        var found = Adb.TryPickPhone("List of devices attached\nAAA\tdevice\nBBB\tdevice\n", out _, out var error);

        Assert.False(found);
        Assert.Contains("--device", error);
        Assert.Contains("PL_DEVICE", error);
    }

    [Fact]
    public void UnauthorizedPhone_SaysAllowUsbDebugging()
    {
        var found = Adb.TryPickPhone("List of devices attached\nAAA\tunauthorized\n", out _, out var error);

        Assert.False(found);
        Assert.Contains("Allow", error);
    }

    [Fact]
    public void OfflinePhone_SaysPlugItInAgain()
    {
        var found = Adb.TryPickPhone("List of devices attached\nAAA\toffline\n", out _, out var error);

        Assert.False(found);
        Assert.Contains("offline", error);
    }

    [Fact]
    public void MissingAndroidHome_SaysWhatToSet()
    {
        var error = Assert.Throws<VisualCheckException>(() => Adb.FindAdbFile(null));

        Assert.Contains("ANDROID_HOME", error.Message);
    }

    [Fact]
    public void PackageInfo_IsRead()
    {
        const string dump = """
            Packages:
              Package [com.suhel.photos] (abc123):
                userId=10345
                versionCode=1 minSdk=29 targetSdk=36
                versionName=0.1
            """;

        var info = PackageInfo.Parse(dump);

        Assert.Equal(new PackageInfo("0.1", 29, 36), info);
    }

    [Fact]
    public void PackageInfo_OfAnUnknownApp_SaysSo()
    {
        Assert.Throws<VisualCheckException>(() => PackageInfo.Parse("Unable to find package: com.suhel.photos"));
    }

    [Fact]
    public void DebugSocketName_UsesTheProcessId()
    {
        Assert.Equal("webview_devtools_remote_1234", PhoneWebView.DebugSocketName(1234));
    }

    [Fact]
    public void TapPoint_IsScaledByThePixelRatio()
    {
        var webView = new ScreenRect(0, 50, 1080, 2340);

        var (x, y) = PhoneScreen.TapPoint(cssX: 100, cssY: 200, pixelRatio: 3, webView);

        Assert.Equal(300, x);
        Assert.Equal(650, y);
    }

    [Fact]
    public void WebViewPlace_IsReadFromTheUiDump()
    {
        const string dump = """<hierarchy><node index="0" class="android.webkit.WebView" package="com.suhel.photos" clickable="true" bounds="[0,0][1080,2340]" /></hierarchy>""";

        Assert.Equal(new ScreenRect(0, 0, 1080, 2340), PhoneScreen.WebViewPlace(dump));
    }

    [Fact]
    public void WebViewPlace_WithoutAWebView_IsNull()
    {
        Assert.Null(PhoneScreen.WebViewPlace("""<hierarchy><node class="android.widget.FrameLayout" bounds="[0,0][10,10]" /></hierarchy>"""));
    }

    [Fact]
    public void StatusBarHeight_IsReadFromTheWindowDump()
    {
        const string dump = "InsetsSource id=37330000 type=statusBars frame=[0,0][1080,99] visible=true";

        Assert.Equal(99, PhoneScreen.StatusBarHeight(dump));
    }

    [Fact]
    public void StatusBarHeight_IsReadFromAnAndroid13WindowDump()
    {
        // Real line from the Oppo F19 Pro+ (Android 13): the type has a different name there.
        const string dump = "        InsetsSource type=ITYPE_STATUS_BAR frame=[0,0][1080,118] visible=true insetsRoundedCornerFrame=false";

        Assert.Equal(118, PhoneScreen.StatusBarHeight(dump));
    }

    [Fact]
    public void StatusBarHeight_WithoutAStatusBarLine_IsNull()
    {
        const string dump = "InsetsSource type=ITYPE_NAVIGATION_BAR frame=[0,2268][1080,2400] visible=true";

        Assert.Null(PhoneScreen.StatusBarHeight(dump));
    }

    [Fact]
    public void WebViewNotOnScreen_IsACheckErrorWithTheOldMessage()
    {
        // A tap helper catches this exact type to close a "Save password?" sheet; every other code still sees a normal check error.
        VisualCheckException error = new WebViewNotOnScreenException();

        Assert.Contains("WebView is not on the screen", error.Message);
    }

    [Fact]
    public void LockScreen_IsRecognised()
    {
        Assert.True(PhoneScreen.IsLocked("  isKeyguardShowing=true"));
        Assert.False(PhoneScreen.IsLocked("  isKeyguardShowing=false"));
    }
}
