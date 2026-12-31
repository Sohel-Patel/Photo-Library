using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

public class AppSettingsTests
{
    [Fact]
    public void PackageId_IsComSuhelPhotos()
    {
        // Decision D2: a new package id is a new app, so this must never change.
        Assert.Equal("com.suhel.photos", MobileProjectFiles.Setting("ApplicationId"));
    }

    [Fact]
    public void VersionCode_IsAWholeNumber_NotBelowTheOneOfTheUpdateTest()
    {
        // Android only installs an update when the version code is higher than the installed one, and never lets it go down.
        // Version code 1 was on the gate phone; code 2 was the update test of task 3.9b (adb install -r kept login, list and permissions);
        // code 3 is the T20 update (tabs open at once, "Backed up" counts photos by fingerprint).
        // code 4 is version 0.2 (task 4.6g: family accounts: Create your account, Change password).
        // code 5 is release 0.2.1 (the server fix of the blank admin pages; released together with the APK).
        // code 6 is release 0.2.2 (the Windows installer brings FFmpeg).
        // code 7 is release 0.3.0 (task 4.9: the phone finds the server again at a new address).
        // code 8 is release 0.4.0 (task 5.1: select many photos and delete them together); code 9 is release 0.4.1 (task 4.10: "Forgot password?");
        // code 10 is release 0.5.0 (task 5.2: "What to back up": Camera only or Everything).
        // Raise it with every release; this test fails if it is ever set back.
        Assert.True(int.TryParse(MobileProjectFiles.Setting("ApplicationVersion"), out var code));
        Assert.True(code >= 11, $"ApplicationVersion is {code}; it must never go below 11.");
    }

    [Fact]
    public void LowestAndroidVersion_IsAndroid10()
    {
        // Decision D5: Android 10 is API level 29.
        Assert.Equal("29.0", MobileProjectFiles.Setting("SupportedOSPlatformVersion"));
    }

    [Fact]
    public void MainPage_KeepsTheWebViewInsideTheSystemBars()
    {
        // Found on an Android 13 phone (Oppo): the page was drawn under the status bar and the WebView reported a safe-area inset of 0,
        // so the title was hidden. MAUI itself must keep the page inside the status bar, the camera hole and the navigation bar.
        var page = MobileProjectFiles.Read("MainPage.xaml");

        // The keyboard is handled by KeyboardRoom (task 3.Rd), not by this frame.
        Assert.Contains("SafeAreaEdges=\"Container\"", page);
    }

    [Fact]
    public void AppIsBuiltForAndroidOnly()
    {
        Assert.Equal("net10.0-android", MobileProjectFiles.Setting("TargetFramework"));
        Assert.Null(MobileProjectFiles.Setting("TargetFrameworks"));
    }

    [Fact]
    public void AndroidCloudBackup_IsOff()
    {
        var manifest = MobileProjectFiles.Read("Platforms", "Android", "AndroidManifest.xml");

        Assert.Contains("android:allowBackup=\"false\"", manifest);
    }

    [Fact]
    public void StartScreen_HasAFixedName()
    {
        var activity = MobileProjectFiles.Read("Platforms", "Android", "MainActivity.cs");

        Assert.Contains("Name = \"com.suhel.photos.MainActivity\"", activity);
    }

    [Fact]
    public void WebViewDebugging_IsOnlyInDebugBuilds()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        // Every use of the developer tools must sit between "#if DEBUG" and "#endif".
        var insideDebugBlocks = Regex.Matches(program, @"#if DEBUG(.*?)#endif", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value);
        var allUses = Regex.Matches(program, "AddBlazorWebViewDeveloperTools").Count;
        var usesInsideDebug = insideDebugBlocks.Sum(block => Regex.Matches(block, "AddBlazorWebViewDeveloperTools").Count);

        Assert.Equal(1, allUses);
        Assert.Equal(allUses, usesInsideDebug);
    }

    [Fact]
    public void MobileUsesTheSharedUi()
    {
        var references = MobileProjectFiles.Project()
            .Descendants("ProjectReference")
            .Select(e => (string?)e.Attribute("Include") ?? "");

        Assert.Contains(references, r => r.EndsWith("PhotoLibrary.UI.csproj", StringComparison.Ordinal));
    }
}
