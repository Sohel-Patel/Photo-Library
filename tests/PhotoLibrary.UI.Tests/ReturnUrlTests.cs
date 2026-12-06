using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Tests;

/// <summary>After login, the app goes back only to pages of this server (no "open redirect").</summary>
public sealed class ReturnUrlTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/albums")]
    [InlineData("/timeline?month=2026-12")]
    public void ReturnUrl_LocalPath_IsKept(string url)
    {
        Assert.Equal(url, ReturnUrl.MakeSafe(url));
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("http://evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("evil.example")]
    public void ReturnUrl_OtherWebsite_BecomesHome(string url)
    {
        Assert.Equal("/", ReturnUrl.MakeSafe(url));
    }

    [Fact]
    public void ReturnUrl_TwoSlashes_BecomesHome()
    {
        Assert.Equal("/", ReturnUrl.MakeSafe("//evil.example/page"));
    }

    [Fact]
    public void ReturnUrl_Backslash_BecomesHome()
    {
        Assert.Equal("/", ReturnUrl.MakeSafe("/\\evil.example"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ReturnUrl_Empty_BecomesHome(string? url)
    {
        Assert.Equal("/", ReturnUrl.MakeSafe(url));
    }

    [Fact]
    public void ReturnUrl_LoginPage_BecomesHome()
    {
        Assert.Equal("/", ReturnUrl.MakeSafe("/login?returnUrl=/"));
    }
}
