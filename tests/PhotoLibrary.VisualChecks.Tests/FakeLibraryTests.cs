using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The made-up big library of check 2.4 (no browser, no server).</summary>
public sealed class FakeLibraryTests
{
    private const string Link = "/api/v1/files/x/small?sig=1";

    [Fact]
    public void FakeLibrary_BucketsAreNewestFirst()
    {
        var library = new FakeLibrary(months: 120, itemsPerMonth: 800, Link);

        Assert.Equal(120, library.Buckets.Count);
        Assert.Equal("2026-12", library.Buckets[0].Month);
        Assert.Equal("2017-01", library.Buckets[^1].Month);
        Assert.Equal(library.Buckets.Select(b => b.Month).OrderDescending(StringComparer.Ordinal), library.Buckets.Select(b => b.Month));
        Assert.All(library.Buckets, bucket => Assert.Equal(800, bucket.Count));
    }

    [Fact]
    public void FakeLibrary_SaysHowManyPhotosCanBeSelected_LikeTheServer()
    {
        var json = new FakeLibrary(months: 2, itemsPerMonth: 10, Link).BucketsJson();

        Assert.Contains("\"maxAssetsPerChange\":1000", json);
    }

    [Fact]
    public void FakeLibrary_PagesFollowTheCursorToTheEnd()
    {
        var library = new FakeLibrary(months: 3, itemsPerMonth: 450, Link, pageSize: 200);
        var items = new List<Guid>();
        var pages = 0;
        string? cursor = null;

        do
        {
            var page = library.Page("2026-11", cursor);
            items.AddRange(page.Items.Select(item => item.Id));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null && pages < 10);

        Assert.Equal(3, pages); // 200 + 200 + 50
        Assert.Equal(450, items.Count);
        Assert.Equal(450, items.Distinct().Count());
    }

    [Fact]
    public void FakeLibrary_PhotosUseTheRealLink_VideosHaveNone()
    {
        var page = new FakeLibrary(months: 1, itemsPerMonth: 80, Link).Page("2026-12", null);

        Assert.All(page.Items.Where(item => item.Type == "Photo"), item => Assert.Equal(Link, item.Urls.Small));
        Assert.All(page.Items.Where(item => item.Type == "Video"), item => Assert.Null(item.Urls.Small));
        Assert.Equal(2, page.Items.Count(item => item.Type == "Video")); // every 40th
        Assert.All(page.Items, item => Assert.Equal("2026-12", item.TakenAtLocal.ToString("yyyy-MM")));
    }

    [Fact]
    public void FakeLibrary_UnknownMonth_GivesAnEmptyLastPage()
    {
        var page = new FakeLibrary(months: 2, itemsPerMonth: 10, Link).Page("1999-01", null);

        Assert.Empty(page.Items);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public void FakeLibrary_ExpectedHeight_CountsHeadersRowsAndGaps()
    {
        // Desktop grid 1168 px: 6 columns of (1168 - 5 x 4) / 6 = 191.33 px. 800 items = 134 rows.
        var library = new FakeLibrary(months: 2, itemsPerMonth: 800, Link);
        var oneMonth = 40 + (134 * ((1168 - 20) / 6.0)) + (133 * 4) + 8;

        Assert.Equal(2 * oneMonth, library.ExpectedGridHeight(1168), precision: 6);
    }
}
