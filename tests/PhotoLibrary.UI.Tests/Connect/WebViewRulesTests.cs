using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Task 3.8d: when the phone's Android System WebView is too old for the app's pages (plain C#, no phone).</summary>
public sealed class WebViewRulesTests
{
    [Theory]
    [InlineData("133.0.6943.137", 133)]
    [InlineData("74.0.3729.186", 74)]
    [InlineData("  139.0.7258.158 ", 139)]
    [InlineData("80", 80)]
    public void TheMajorVersion_IsTheFirstNumber(string name, int expected)
    {
        Assert.Equal(expected, WebViewRules.MajorVersion(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("beta")]
    [InlineData("-5.0")]
    public void ANameThatIsNoVersion_HasNoMajorVersion(string? name)
    {
        Assert.Null(WebViewRules.MajorVersion(name));
    }

    [Theory]
    [InlineData("74.0.3729.186")] // the Android 10 emulator: the page cannot start
    [InlineData("79.9")]
    public void AnOldWebView_IsTooOld(string version)
    {
        Assert.Equal(WebViewState.TooOld, WebViewRules.Check(version));
    }

    [Theory]
    [InlineData("80.0.3987.162")]
    [InlineData("133.0.6943.137")] // the Android 16 emulator
    [InlineData("139.0.7258.158")] // the Oppo
    public void ANewEnoughWebView_IsFine(string version)
    {
        Assert.Equal(WebViewState.Fine, WebViewRules.Check(version));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    public void AVersionThatIsNotKnown_IsFine_SoTheAppJustTries(string? version)
    {
        Assert.Equal(WebViewState.Fine, WebViewRules.Check(version));
    }

    [Fact]
    public void TheMessage_SendsThePersonToThePlayStore_ForAndroidSystemWebView()
    {
        Assert.Contains("Play Store", WebViewRules.Message, StringComparison.Ordinal);
        Assert.Equal("market://details?id=com.google.android.webview", WebViewRules.PlayStoreAddress);
        Assert.Equal("https://play.google.com/store/apps/details?id=com.google.android.webview", WebViewRules.WebAddress);
    }
}
