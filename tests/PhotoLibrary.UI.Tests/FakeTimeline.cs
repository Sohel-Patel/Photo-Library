using System.Net;
using System.Net.Http.Json;
using System.Web;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Timeline;

namespace PhotoLibrary.UI.Tests;

/// <summary>One month of the pretend library. The first photos are videos, then photos without a thumbnail, then ready photos.</summary>
/// <param name="Month">For example "2026-12".</param>
/// <param name="Count">How many photos and videos the month really has.</param>
/// <param name="ReportedCount">What the list of months says (default: the real number). Different: photos were added or deleted meanwhile.</param>
internal sealed record FakeMonth(string Month, int Count, int Videos = 0, int Pending = 0, int? ReportedCount = null);

/// <summary>
/// The timeline part of <see cref="FakeServer"/>: a pretend library with months and pages, like the real
/// <c>timeline/buckets</c> and <c>assets?month=&amp;cursor=</c>. The cursor is opaque to the grid, here it is "after-5".
/// </summary>
internal sealed class FakeTimeline
{
    private int _activeRequests;

    /// <summary>The months, newest first (the real server sorts them; the pretend one keeps the order it is given).</summary>
    public List<FakeMonth> Months { get; } = [];

    /// <summary>How many photos one page has.</summary>
    public int PageSize { get; set; } = 200;

    /// <summary>Every page request, in order.</summary>
    public List<(string Month, string? Cursor)> PageRequests { get; } = [];

    /// <summary>Page requests for these months answer 500.</summary>
    public HashSet<string> MonthsThatFail { get; } = [];

    /// <summary>When set, a page answer waits until the test completes it (the request is on its way).</summary>
    public TaskCompletionSource? PageGate { get; set; }

    /// <summary>The most page requests that were open at the same moment (the grid must ask for one page at a time).</summary>
    public int MostRequestsAtOnce { get; private set; }

    public HttpResponseMessage Buckets() =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new TimelineBucketsResponse(
                [.. Months.Select(m => new TimelineBucket(m.Month, m.ReportedCount ?? m.Count))])),
        };

    public async Task<HttpResponseMessage> PageAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
        var month = query["month"] ?? "";
        var cursor = query["cursor"];
        PageRequests.Add((month, cursor));

        _activeRequests++;
        MostRequestsAtOnce = Math.Max(MostRequestsAtOnce, _activeRequests);
        try
        {
            await Task.Yield(); // lets a second request start, if the grid would (it must not)
            if (PageGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            var fake = Months.FirstOrDefault(m => m.Month == month);
            if (fake is null || MonthsThatFail.Contains(month))
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            var start = 0;
            if (cursor is not null)
            {
                if (!cursor.StartsWith("after-", StringComparison.Ordinal) || !int.TryParse(cursor["after-".Length..], out var last))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                start = last + 1;
            }

            var end = Math.Min(start + PageSize, fake.Count);
            var items = Enumerable.Range(start, Math.Max(0, end - start)).Select(i => Item(fake, i)).ToList();
            var next = end < fake.Count ? $"after-{end - 1}" : null;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new AssetPageResponse(items, next)) };
        }
        finally
        {
            _activeRequests--;
        }
    }

    /// <summary>The small-thumbnail link the pretend server gives to photo number <paramref name="index"/> of a month.</summary>
    public static string SmallLink(string month, int index) => $"/api/v1/files/{IdOf(month, index):N}/small?sig=fake";

    /// <summary>The preview link the pretend server gives to photo number <paramref name="index"/> of a month.</summary>
    public static string PreviewLink(string month, int index) => $"/api/v1/files/{IdOf(month, index):N}/preview?sig=fake";

    private static AssetSummary Item(FakeMonth fake, int index)
    {
        var id = IdOf(fake.Month, index);
        var isVideo = index < fake.Videos;
        var isReady = !isVideo && index >= fake.Videos + fake.Pending;
        var time = new DateTime(int.Parse(fake.Month[..4]), int.Parse(fake.Month[5..]), 1, 12, 0, 0).AddMinutes(fake.Count - index);

        return new AssetSummary(
            id,
            isVideo ? "Video" : "Photo",
            isVideo ? "video/mp4" : "image/jpeg",
            $"{fake.Month}-{index}.jpg",
            SizeBytes: 1000,
            Width: isReady ? 400 : null,
            Height: isReady ? 300 : null,
            DurationSeconds: isVideo ? 5 : null,
            DateTime.SpecifyKind(time, DateTimeKind.Utc),
            time,
            ThumbStatus: isReady ? "Ready" : "Pending",
            IsFavorite: false,
            new AssetUrls(
                isReady ? SmallLink(fake.Month, index) : null,
                isReady ? PreviewLink(fake.Month, index) : null,
                $"/api/v1/files/{id:N}/original?sig=fake"));
    }

    // The same month and number always give the same id.
    private static Guid IdOf(string month, int index) =>
        new(index, short.Parse(month[..4]), short.Parse(month[5..]), 0, 0, 0, 0, 0, 0, 0, 0);
}
