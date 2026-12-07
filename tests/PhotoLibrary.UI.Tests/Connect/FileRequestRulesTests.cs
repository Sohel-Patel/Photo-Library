using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>Which requests of the page the phone app serves from the server, refuses, or leaves to itself.</summary>
public class FileRequestRulesTests
{
    private const string Id = "0123456789abcdef0123456789abcdef";

    private static FileRequestDecision Decide(string url, string method = "GET") => FileRequestRules.Decide(method, new Uri(url));

    [Theory]
    [InlineData("small")]
    [InlineData("preview")]
    [InlineData("original")]
    public void ReadingAFile_AtTheAppAddress_IsServedFromTheServer(string kind)
    {
        Assert.Equal(FileRequestDecision.ServeFile, Decide($"https://0.0.0.1/api/v1/files/{Id}/{kind}?u=1&v=2&exp=3&sig=abc"));
    }

    [Fact]
    public void HeadOfAFile_IsRefused()
    {
        // The server answers GET only; the page never sends HEAD.
        Assert.Equal(FileRequestDecision.Refuse, Decide($"https://0.0.0.1/api/v1/files/{Id}/original?sig=a", "HEAD"));
    }

    [Theory]
    [InlineData("https://0.0.0.1/api/v1/auth/me")]
    [InlineData("https://0.0.0.1/api/v1/auth/logout")]
    [InlineData("https://0.0.0.1/api/v1/timeline/buckets")]
    [InlineData("https://0.0.0.1/api/v1/assets?month=2026-12")]
    [InlineData("https://0.0.0.1/api/v1/trash")]
    [InlineData("https://0.0.0.1/api/v1/server/info")]
    [InlineData("https://0.0.0.1/api/v1/admin/phone-addresses")]
    [InlineData("https://0.0.0.1/api/v1/files")]
    [InlineData("https://0.0.0.1/api/v1/files/")]
    [InlineData("https://0.0.0.1/api/v1/files/0123456789abcdef0123456789abcdef")]
    [InlineData("https://0.0.0.1/api/v1/files/0123456789abcdef0123456789abcdef/thumb")]
    [InlineData("https://0.0.0.1/api/v1/files/0123456789abcdef0123456789abcdef/original/more")]
    [InlineData("https://0.0.0.1/api/v1/files/0123456789abcdef0123456789abcdef/original/")]
    [InlineData("https://0.0.0.1/api/v1/files/not-an-id/original")]
    [InlineData("https://0.0.0.1/api/v1/files/0123456789abcdef0123456789abcdef/../../auth/me")]
    [InlineData("https://0.0.0.1/api/v1/files/0123456789abcdef0123456789abcdef/%2e%2e/%2e%2e/auth/me")]
    [InlineData("https://0.0.0.1/api/v1/files/0123456789abcdef0123456789abcdef%2f..%2f..%2fauth%2fme/original")]
    [InlineData("https://0.0.0.1/api/v2/files/0123456789abcdef0123456789abcdef/original")]
    [InlineData("https://0.0.0.1/API/v1/auth/me")]
    [InlineData("https://0.0.0.1/api")]
    [InlineData("https://0.0.0.1/api/")]
    public void EveryOtherPathUnderApi_IsRefused(string url)
    {
        Assert.Equal(FileRequestDecision.Refuse, Decide(url));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public void WritingToAFilePath_IsRefused(string method)
    {
        Assert.Equal(FileRequestDecision.Refuse, Decide($"https://0.0.0.1/api/v1/files/{Id}/original?sig=a", method));
    }

    [Fact]
    public void AFileLinkWithLoginDataInTheAddress_IsRefused()
    {
        Assert.Equal(FileRequestDecision.Refuse, Decide($"https://user:pass@0.0.0.1/api/v1/files/{Id}/original?sig=a"));
    }

    [Theory]
    [InlineData("https://0.0.0.1/")]
    [InlineData("https://0.0.0.1/index.html")]
    [InlineData("https://0.0.0.1/_framework/blazor.webview.js")]
    [InlineData("https://0.0.0.1/_content/PhotoLibrary.UI/js/viewer.js")]
    [InlineData("https://0.0.0.1/app.css")]
    [InlineData("https://0.0.0.1/trash")]
    [InlineData("https://0.0.0.1/settings")]
    public void TheAppsOwnFiles_AreLeftToTheApp(string url)
    {
        Assert.Equal(FileRequestDecision.LeaveToApp, Decide(url));
    }

    [Theory]
    [InlineData("http://192.168.1.20:5080/api/v1/files/0123456789abcdef0123456789abcdef/small?sig=a")]
    [InlineData("https://example.com/api/v1/auth/me")]
    [InlineData("https://0.0.0.1.example.com/api/v1/auth/me")]
    public void OtherAddresses_AreNotOurBusiness(string url)
    {
        // The page never asks for these (its links have no host); the WebView's own rules deal with them (http is blocked).
        Assert.Equal(FileRequestDecision.LeaveToApp, Decide(url));
    }

    [Fact]
    public void QueryOfTheLink_GoesToTheServerLetterForLetter()
    {
        var uri = new Uri("https://0.0.0.1/api/v1/files/" + Id + "/original?u=a%2Bb&v=3&exp=17&sig=x%2Fy%3D%3D");

        Assert.Equal("api/v1/files/" + Id + "/original?u=a%2Bb&v=3&exp=17&sig=x%2Fy%3D%3D", FileRequestRules.PathAndQueryForServer(uri));
    }
}
