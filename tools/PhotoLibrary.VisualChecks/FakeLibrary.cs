using System.Globalization;
using System.Text.Json;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Timeline;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// A made-up library that lives only in the check: <paramref name="months"/> months with
/// <paramref name="itemsPerMonth"/> photos and videos each, newest month first (December 2026 and back).
/// Check 2.4 answers the page's <c>timeline/buckets</c> and <c>assets</c> requests with it, so the browser sees a
/// big library without one photo being uploaded. Every photo uses the same real thumbnail link
/// (<paramref name="smallLink"/>), so the browser downloads one picture and draws it everywhere.
/// </summary>
public sealed class FakeLibrary(int months, int itemsPerMonth, string smallLink, int pageSize = 200)
{
    /// <summary>The newest month of every fake library. Fixed, so a run looks the same every time.</summary>
    public static readonly DateOnly NewestMonth = new(2026, 12, 1);

    /// <summary>Every this-many-th item is a video (no thumbnail, a play icon).</summary>
    public const int VideoEvery = 40;

    /// <summary>How many photos may be selected (the server's default). Without it the page would be a grid without selection.</summary>
    public const int SelectionLimit = 1000;

    // Must be the same numbers as GridLayout.cs and the "Photo grid" styles in app.css.
    private const double Gap = 4;
    private const double MonthHeader = 40;
    private const double MonthMarginBottom = 8;

    public int MonthCount => months;

    public int ItemsPerMonth => itemsPerMonth;

    public int PageSize => pageSize;

    public int TotalItems => months * itemsPerMonth;

    /// <summary>Every month, newest first, each with <see cref="ItemsPerMonth"/> items.</summary>
    public IReadOnlyList<TimelineBucket> Buckets { get; } =
        Enumerable.Range(0, months).Select(i => new TimelineBucket(MonthKey(i), itemsPerMonth)).ToList();

    /// <summary>"yyyy-MM" of the month <paramref name="index"/> places after the newest one.</summary>
    public static string MonthKey(int index) =>
        NewestMonth.AddMonths(-index).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>
    /// One page of a month, like the server: <see cref="PageSize"/> items from the place the cursor says, and the
    /// cursor of the next page (null on the last page). An unknown month or a bad cursor gives an empty last page.
    /// </summary>
    public AssetPageResponse Page(string month, string? cursor)
    {
        var index = Buckets.Select(b => b.Month).ToList().IndexOf(month);
        var start = 0;
        if (index < 0 || (!string.IsNullOrEmpty(cursor) && !int.TryParse(cursor, CultureInfo.InvariantCulture, out start)) || start < 0)
        {
            return new AssetPageResponse([], null);
        }

        var end = Math.Min(itemsPerMonth, start + pageSize);
        var items = Enumerable.Range(start, Math.Max(0, end - start)).Select(i => Item(index, i)).ToList();
        var next = end < itemsPerMonth ? end.ToString(CultureInfo.InvariantCulture) : null;
        return new AssetPageResponse(items, next);
    }

    /// <summary>The answer of <c>timeline/buckets</c> as JSON (the same shape the server sends).</summary>
    public string BucketsJson() => JsonSerializer.Serialize(new TimelineBucketsResponse(Buckets) { MaxAssetsPerChange = SelectionLimit }, JsonSerializerOptions.Web);

    /// <summary>The answer of <c>assets?month=&amp;cursor=</c> as JSON.</summary>
    public string PageJson(string month, string? cursor) => JsonSerializer.Serialize(Page(month, cursor), JsonSerializerOptions.Web);

    /// <summary>
    /// How tall the whole grid should be on a grid <paramref name="gridWidth"/> pixels wide: for each month its header,
    /// its rows of square cells with the gaps between them, and the space under it. Worked out here on its own (not
    /// with GridLayout), so the check compares the page with an independent answer.
    /// </summary>
    public double ExpectedGridHeight(double gridWidth)
    {
        var smallestCell = gridWidth < 600 ? 110 : 180;
        var columns = Math.Max(3, (int)Math.Floor((gridWidth + Gap) / (smallestCell + Gap)));
        var cell = (gridWidth - ((columns - 1) * Gap)) / columns;
        var rows = (itemsPerMonth + columns - 1) / columns;
        var cells = rows == 0 ? 0 : (rows * cell) + ((rows - 1) * Gap);
        return months * (MonthHeader + cells + MonthMarginBottom);
    }

    // Item i of month m: newest first inside the month (item 0 is the last day of the month), every 40th a video.
    private AssetSummary Item(int monthIndex, int i)
    {
        var id = new Guid($"{monthIndex:x8}-0000-4000-8000-{i:x12}");
        var monthStart = NewestMonth.AddMonths(-monthIndex).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var taken = monthStart.AddMonths(1).AddMinutes(-(i + 1) * 30.0 * 24 * 60 / Math.Max(1, itemsPerMonth));
        var isVideo = i % VideoEvery == VideoEvery - 1;
        return new AssetSummary(
            id,
            isVideo ? "Video" : "Photo",
            isVideo ? "video/mp4" : "image/jpeg",
            isVideo ? $"VID_{i:0000}.mp4" : $"IMG_{i:0000}.jpg",
            SizeBytes: 3_000_000,
            Width: 4000,
            Height: 3000,
            DurationSeconds: isVideo ? 12 : null,
            TakenAtUtc: taken,
            TakenAtLocal: DateTime.SpecifyKind(taken, DateTimeKind.Unspecified),
            ThumbStatus: isVideo ? "Pending" : "Ready",
            IsFavorite: false,
            new AssetUrls(isVideo ? null : smallLink, isVideo ? null : smallLink, smallLink));
    }
}
