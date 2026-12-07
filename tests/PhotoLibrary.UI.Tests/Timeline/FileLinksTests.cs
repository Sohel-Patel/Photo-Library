using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>
/// The links to pictures and videos. The server sends short links (<c>/api/v1/files/...</c>). They stay short in both apps:
/// in the web app they go to the server, in the phone app they go to the app itself, which fetches the file from the server
/// (<c>FileProxy</c>). A link to any other host is never used.
/// </summary>
public sealed class FileLinksTests : IDisposable
{
    private const string ShortLink = "/api/v1/files/0123abcd/small?u=1&v=2&exp=1799999999&sig=abc";

    private readonly TestApp _app = new();
    private readonly CancellationToken _ct = CancellationToken.None;

    public void Dispose() => _app.Dispose();

    // ----- One link -----

    [Fact]
    public void FileLink_StaysAnAppOriginLink_WithoutTheServerAddress()
    {
        // The phone page is https://0.0.0.1/ : the link must NOT get the server's http address (the WebView would block it).
        Assert.Equal(ShortLink, FileLinks.Default.Complete(ShortLink));
    }

    [Theory]
    [InlineData("/api/v1/files/1/original?u=a%2Bb&v=3&exp=17&sig=x%2Fy%3D%3D")]
    [InlineData("/api/v1/files/1/original?sig=a+b/c==&exp=0017")]
    [InlineData("/api/v1/files/1/original?sig=%7e%7E&x=%20 y")]
    public void SignatureOfTheLink_IsKeptExactly(string link)
    {
        // The server signed these letters. A tidied-up copy (other escaping, other order) would be refused.
        Assert.Equal(link, FileLinks.Default.Complete(link));
    }

    [Theory]
    [InlineData("http://evil.example/api/v1/files/1/small?sig=a")]
    [InlineData("http://192.168.1.20:5080/api/v1/files/1/small?sig=a")] // even the server's own address: the app adds it, not the server
    [InlineData("https://192.168.1.20:5080/api/v1/files/1/small?sig=a")]
    [InlineData("//evil.example/api/v1/files/1/small?sig=a")]
    [InlineData("/\\evil.example/api/v1/files/1/small?sig=a")]
    [InlineData("api/v1/files/1/small?sig=a")]
    [InlineData("file:///etc/passwd")]
    [InlineData("")]
    [InlineData(null)]
    public void LinkToAnotherHost_IsDropped(string? link)
    {
        Assert.Null(FileLinks.Default.Complete(link));
    }

    [Fact]
    public void LinkToAnotherHost_GivesNoOriginalAndNoPictures()
    {
        var asset = AssetWithLinks("http://evil.example/s", "//evil.example/p", "http://evil.example/o");

        var completed = FileLinks.Default.Complete(asset);

        Assert.Null(completed.Urls.Small);
        Assert.Null(completed.Urls.Preview);
        Assert.Equal("", completed.Urls.Original); // the original is not optional in the contract: empty means "no link"
    }

    [Fact]
    public void MissingPictureLinks_StayMissing()
    {
        var asset = AssetWithLinks(null, null, ShortLink);

        var completed = FileLinks.Default.Complete(asset);

        Assert.Null(completed.Urls.Small);
        Assert.Null(completed.Urls.Preview);
        Assert.Equal(ShortLink, completed.Urls.Original);
    }

    // ----- Through the clients -----

    [Fact]
    public async Task GridAndTrashPages_KeepTheirAppOriginLinks()
    {
        _app.Server.Timeline.Months.Add(new("2026-12", 4));
        var inTrash = _app.Server.Timeline.PutInTrash("2026-12", 2);
        await _app.LoginAsync();

        var grid = await new TimelineClient(_app.Api).GetPageAsync("2026-12", null, _ct);
        var trash = await new TrashClient(_app.Api).GetPageAsync(null, _ct);

        Assert.NotEmpty(grid.Value!.Items);
        Assert.All(grid.Value.Items, AssertAllLinksAreAppOrigin);
        var trashed = Assert.Single(trash.Value!.Items);
        Assert.Equal(inTrash, trashed.Asset.Id);
        AssertAllLinksAreAppOrigin(trashed.Asset);
    }

    [Fact]
    public async Task FailedCall_StaysAFailedCall()
    {
        _app.Server.Timeline.Months.Add(new("2026-12", 2));
        _app.Server.Timeline.MonthsThatFail.Add("2026-12");
        await _app.LoginAsync();

        var outcome = await new TimelineClient(_app.Api).GetPageAsync("2026-12", null, _ct);

        Assert.False(outcome.Ok);
        Assert.Null(outcome.Value);
        Assert.Equal(500, outcome.StatusCode);
    }

    private static void AssertAllLinksAreAppOrigin(AssetSummary asset)
    {
        foreach (var link in new[] { asset.Urls.Small, asset.Urls.Preview, asset.Urls.Original })
        {
            if (link is not null)
            {
                Assert.StartsWith("/api/v1/files/", link);
            }
        }

        Assert.StartsWith("/api/v1/files/", asset.Urls.Original);
    }

    private static AssetSummary AssetWithLinks(string? small, string? preview, string original) => new(
        Guid.NewGuid(), "Photo", "image/jpeg", "a.jpg", 10, 100, 100, null,
        new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 1), "Ready", false,
        new AssetUrls(small, preview, original));
}
