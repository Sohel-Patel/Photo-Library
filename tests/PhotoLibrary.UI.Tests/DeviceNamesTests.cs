using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Tests;

/// <summary>The device name made from the browser's user agent text.</summary>
public sealed class DeviceNamesTests
{
    [Theory]
    [InlineData("Web: Chrome on Windows", true)]
    [InlineData("Web: browser on Linux", true)]
    [InlineData("Web browser", true)]
    [InlineData("Galaxy S21 FE", false)]
    [InlineData("Android phone", false)]
    [InlineData("Visual checks (admin)", false)]
    public void BrowserLogins_AreToldFromPhones_ByTheirName(string name, bool isBrowser)
    {
        Assert.Equal(isBrowser, PhotoLibrary.Contracts.Auth.DeviceKinds.IsBrowser(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36")]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64) Gecko/20100101 Firefox/130.0")]
    [InlineData("curl/8")]
    public void EveryNameTheWebAppMakes_IsABrowserLogin(string? userAgent)
    {
        Assert.True(PhotoLibrary.Contracts.Auth.DeviceKinds.IsBrowser(DeviceNames.FromUserAgent(userAgent)));
    }

    [Fact]
    public void DeviceName_ChromeOnWindows()
    {
        const string ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";

        Assert.Equal("Web: Chrome on Windows", DeviceNames.FromUserAgent(ua));
    }

    [Fact]
    public void DeviceName_EdgeOnWindows_IsNotCalledChrome()
    {
        const string ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0";

        Assert.Equal("Web: Edge on Windows", DeviceNames.FromUserAgent(ua));
    }

    [Fact]
    public void DeviceName_SafariOnIPhone()
    {
        const string ua = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1";

        Assert.Equal("Web: Safari on iPhone", DeviceNames.FromUserAgent(ua));
    }

    [Fact]
    public void DeviceName_ChromeOnAndroid()
    {
        const string ua = "Mozilla/5.0 (Linux; Android 15; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Mobile Safari/537.36";

        Assert.Equal("Web: Chrome on Android", DeviceNames.FromUserAgent(ua));
    }

    [Fact]
    public void DeviceName_FirefoxOnLinux()
    {
        const string ua = "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0";

        Assert.Equal("Web: Firefox on Linux", DeviceNames.FromUserAgent(ua));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SomeRobot/1.0")]
    public void DeviceName_UnknownBrowser_IsWebBrowser(string? ua)
    {
        Assert.Equal("Web browser", DeviceNames.FromUserAgent(ua));
    }
}
