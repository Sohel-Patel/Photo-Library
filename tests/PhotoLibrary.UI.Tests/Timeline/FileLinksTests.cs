using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>
/// The links to pictures and videos. The server sends short links (<c>/api/v1/files/...</c>); in the phone app they
/// need the server's address in front, in the web app they stay as they are.
/// </summary>
public sealed class FileLinksTests : IDisposable
{
    private const string ShortLink = "/api/v1/files/0123abcd/small?u=1&v=2&exp=1799999999&sig=abc";

    private static readonly Uri PhoneServer = new("http://192.168.1.20:5080/");

    private readonly TestApp _app = new();
    private readonly CancellationToken _ct = CancellationToken.None;

    public void Dispose() => _app.Dispose();

    private static FileLinks InTheApp(Uri? address = null) => new(() => address ?? PhoneServer);

    // ----- One link -----

    [Fact]
    public void RelativeFileLink_GetsTheServerAddressInFront()
    {
        var link = InTheApp().Complete(ShortLink);

        Assert.Equal("http://192.168.1.20:5080/api/v1/files/0123abcd/small?u=1&v=2&exp=1799999999&sig=abc", link);
    }

    [Fact]
    public void WebApp_FileLinksStayRelative()
    {
        Assert.Equal(ShortLink, FileLinks.Relative.Complete(ShortLink));
    }

    [Theory]
    [InlineData("/api/v1/files/1/original?u=a%2Bb&v=3&exp=17&sig=x%2Fy%3D%3D")]
    [InlineData("/api/v1/files/1/original?sig=a+b/c==&exp=0017")]
    [InlineData("/api/v1/files/1/original?sig=%7e%7E&x=%20 y")]
    public void SignatureOfTheLink_IsKeptExactly(string link)
    {
        // The server signed these letters. A tidied-up copy (other escaping, other order) would be refused.
        Assert.Equal("http://192.168.1.20:5080" + link, InTheApp().Complete(link));
        Assert.Equal(link, FileLinks.Relative.Complete(link));
    }

    [Theory]
    [InlineData("http://evil.example/api/v1/files/1/small?sig=a")]
    [InlineData("https://192.168.1.20:5080/api/v1/files/1/small?sig=a")]
    [InlineData("//evil.example/api/v1/files/1/small?sig=a")]
    [InlineData("/\\evil.example/api/v1/files/1/small?sig=a")]
    [InlineData("api/v1/files/1/small?sig=a")]
    [InlineData("file:///etc/passwd")]
    [InlineData("")]
    [InlineData(null)]
    public void LinkToAnotherHost_IsDropped(string? link)
    {
        Assert.Null(InTheApp().Complete(link));
        Assert.Null(FileLinks.Relative.Complete(link));
    }

    [Fact]
    public void LinkToAnotherHost_GivesNoOriginalAndNoPictures()
    {
        var asset = AssetWithLinks("http://evil.example/s", "//evil.example/p", "http://evil.example/o");

        var completed = InTheApp().Complete(asset);

        Assert.Null(completed.Urls.Small);
        Assert.Null(completed.Urls.Preview);
        Assert.Equal("", completed.Urls.Original); // the original is not optional in the contract: empty means "no link"
    }

    [Fact]
    public void MissingPictureLinks_StayMissing()
    {
        var asset = AssetWithLinks(null, null, ShortLink);

        var completed = InTheApp().Complete(asset);

        Assert.Null(completed.Urls.Small);
        Assert.Null(completed.Urls.Preview);
        Assert.StartsWith("http://192.168.1.20:5080/", completed.Urls.Original);
    }

    // ----- Through the clients -----

    [Fact]
    public async Task NewAddressOfTheSameServer_IsUsedForTheNextPage()
    {
        _app.Server.Timeline.Months.Add(new("2026-12", 2));
        await _app.LoginAsync();
        var address = new Uri("http://192.168.1.20:5080/");
        var client = new TimelineClient(_app.Api, new FileLinks(() => address));

        var before = await client.GetPageAsync("2026-12", null, _ct);
        address = new Uri("http://192.168.1.77:5080/"); // the router gave the server a new address
        var after = await client.GetPageAsync("2026-12", null, _ct);

        Assert.All(before.Value!.Items, item => Assert.StartsWith("http://192.168.1.20:5080/api/v1/files/", item.Urls.Small));
        Assert.All(after.Value!.Items, item => Assert.StartsWith("http://192.168.1.77:5080/api/v1/files/", item.Urls.Small));
    }

    [Fact]
    public async Task GridAndTrashPages_HaveFullLinksInTheApp()
    {
        _app.Server.Timeline.Months.Add(new("2026-12", 4));
        var inTrash = _app.Server.Timeline.PutInTrash("2026-12", 2);
        await _app.LoginAsync();
        var links = InTheApp();

        var grid = await new TimelineClient(_app.Api, links).GetPageAsync("2026-12", null, _ct);
        var trash = await new TrashClient(_app.Api, links).GetPageAsync(null, _ct);

        Assert.NotEmpty(grid.Value!.Items);
        Assert.All(grid.Value.Items, AssertAllLinksAreFull);
        var trashed = Assert.Single(trash.Value!.Items);
        Assert.Equal(inTrash, trashed.Asset.Id);
        AssertAllLinksAreFull(trashed.Asset);
    }

    [Fact]
    public async Task WithoutFileLinks_TheClientsKeepTheLinksShort()
    {
        _app.Server.Timeline.Months.Add(new("2026-12", 2));
        await _app.LoginAsync();

        var grid = await new TimelineClient(_app.Api).GetPageAsync("2026-12", null, _ct);

        Assert.All(grid.Value!.Items, item => Assert.StartsWith("/api/v1/files/", item.Urls.Small));
    }

    [Fact]
    public async Task FailedCall_StaysAFailedCall()
    {
        _app.Server.Timeline.Months.Add(new("2026-12", 2));
        _app.Server.Timeline.MonthsThatFail.Add("2026-12");
        await _app.LoginAsync();

        var outcome = await new TimelineClient(_app.Api, InTheApp()).GetPageAsync("2026-12", null, _ct);

        Assert.False(outcome.Ok);
        Assert.Null(outcome.Value);
        Assert.Equal(500, outcome.StatusCode);
    }

    private static void AssertAllLinksAreFull(AssetSummary asset)
    {
        foreach (var link in new[] { asset.Urls.Small, asset.Urls.Preview, asset.Urls.Original })
        {
            if (link is not null)
            {
                Assert.StartsWith("http://192.168.1.20:5080/api/v1/files/", link);
            }
        }

        Assert.StartsWith("http://192.168.1.20:5080/api/v1/files/", asset.Urls.Original);
    }

    private static AssetSummary AssetWithLinks(string? small, string? preview, string original) => new(
        Guid.NewGuid(), "Photo", "image/jpeg", "a.jpg", 10, 100, 100, null,
        new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 1), "Ready", false,
        new AssetUrls(small, preview, original));
}
