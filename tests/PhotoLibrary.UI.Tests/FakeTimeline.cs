using System.Net;
using System.Net.Http.Json;
using System.Web;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Timeline;
using PhotoLibrary.Contracts.Trash;

namespace PhotoLibrary.UI.Tests;

/// <summary>One month of the pretend library. The first photos are videos, then photos without a thumbnail, then ready photos.</summary>
/// <param name="Month">For example "2026-12".</param>
/// <param name="Count">How many photos and videos the month really has.</param>
/// <param name="ReportedCount">What the list of months says (default: the real number). Different: photos were added or deleted meanwhile.</param>
// The first <Videos> items are videos; of those, the first <VideosWithPoster> have a poster (thumbnails Ready),
// and a video that is Failed has none. The next <Pending> items are photos without thumbnails.
internal sealed record FakeMonth(string Month, int Count, int Videos = 0, int Pending = 0, int? ReportedCount = null, int VideosWithPoster = 0);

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

    /// <summary>The list of months answers 500.</summary>
    public bool BucketsFail { get; set; }

    public HttpResponseMessage Buckets() =>
        BucketsFail ? new(HttpStatusCode.InternalServerError) : new(HttpStatusCode.OK)
        {
            // A month that has only items in the trash is not listed (like the real server).
            Content = JsonContent.Create(new TimelineBucketsResponse(
                [.. Months
                    .Where(m => LiveCount(m) > 0)
                    .Select(m => new TimelineBucket(m.Month, m.ReportedCount ?? LiveCount(m)))]) { MaxAssetsPerChange = MaxAssetsPerChange }),
        };

    /// <summary>How many items one request may change. Null: an older server that has no such requests.</summary>
    public int? MaxAssetsPerChange { get; set; } = 1000;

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
            // The page is made when the request ARRIVES, like the real server does. If an item goes to the trash while
            // the answer waits at the gate, the page still has it: the grid must not show it again.
            var fake = Months.FirstOrDefault(m => m.Month == month);
            var badCursor = false;
            AssetPageResponse? snapshot = null;
            if (fake is not null)
            {
                var start = 0;
                if (cursor is not null)
                {
                    badCursor = !cursor.StartsWith("after-", StringComparison.Ordinal) || !int.TryParse(cursor["after-".Length..], out start);
                    start++;
                }

                snapshot = badCursor ? null : PageOf(fake, start);
            }

            await Task.Yield(); // lets a second request start, if the grid would (it must not)
            if (PageGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            if (fake is null || MonthsThatFail.Contains(month))
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return badCursor
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(snapshot) };
        }
        finally
        {
            _activeRequests--;
        }
    }

    // The cursor is a place in the month (the number of the last item shown), not a count: items that went to the trash
    // are skipped, and the numbers of the others stay the same (like "time + id" on the real server).
    private AssetPageResponse PageOf(FakeMonth fake, int start)
    {
        var live = Enumerable.Range(start, Math.Max(0, fake.Count - start)).Where(i => IsLive(fake.Month, i)).ToList();
        var page = live.Take(PageSize).ToList();
        var next = live.Count > page.Count ? $"after-{page[^1]}" : null;
        return new AssetPageResponse([.. page.Select(i => Item(fake, i))], next);
    }

    // ----- The trash -----

    private readonly Dictionary<Guid, DateTime> _trashed = []; // id -> when it was moved to the trash
    private readonly HashSet<Guid> _gone = [];                 // deleted forever
    private int _trashClock;

    /// <summary>Move to trash, restore, delete forever and empty trash all answer 500 (the server is broken).</summary>
    public bool TrashRequestsFail { get; set; }

    /// <summary>Restore of these ids answers 409 with this message.</summary>
    public Dictionary<Guid, string> RestoreConflicts { get; } = [];

    /// <summary>The trash list page size (the real server uses the same size as the timeline pages).</summary>
    public int TrashPageSize { get; set; } = 200;

    /// <summary>The "days left" the pretend trash list shows.</summary>
    public int DaysLeft { get; set; } = 29;

    /// <summary>Ids of every move-to-trash request, in order.</summary>
    public List<Guid> MoveRequests { get; } = [];

    /// <summary>Ids of every restore request, in order.</summary>
    public List<Guid> RestoreRequests { get; } = [];

    /// <summary>Ids of every delete-forever request, in order.</summary>
    public List<Guid> DeleteForeverRequests { get; } = [];

    /// <summary>How many "empty trash" requests came in.</summary>
    public int EmptyRequests { get; private set; }

    /// <summary>When set, a trash list answer waits until the test completes it.</summary>
    public TaskCompletionSource? TrashGate { get; set; }

    /// <summary>
    /// When set, the answer to "move to trash" waits until the test completes it. The server has moved the item
    /// already when it waits: only the answer is slow.
    /// </summary>
    public TaskCompletionSource? MoveGate { get; set; }

    /// <summary>
    /// When set, the answers to restore, delete forever and empty trash wait until the test completes it. The server
    /// has done the work already when it waits: only the answer is slow.
    /// </summary>
    public TaskCompletionSource? ActionGate { get; set; }

    /// <summary>The cursor of every trash list request, in order (null: the first page).</summary>
    public List<string?> TrashPageRequests { get; } = [];

    /// <summary>The item is gone on the server (deleted forever somewhere else), though a page loaded earlier still shows it.</summary>
    public void MakeGone(string month, int index) => _gone.Add(IdOf(month, index));

    /// <summary>The id of photo number <paramref name="index"/> of a month.</summary>
    public static Guid Id(string month, int index) => IdOf(month, index);

    /// <summary>Puts photo number <paramref name="index"/> of a month in the trash, as if it had been moved there before.</summary>
    public Guid PutInTrash(string month, int index)
    {
        var id = IdOf(month, index);
        _trashed[id] = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc).AddMinutes(_trashClock++);
        return id;
    }

    /// <summary>The ids in the trash now, the one moved there last first.</summary>
    public IReadOnlyList<Guid> TrashedIds => [.. _trashed.OrderByDescending(t => t.Value).Select(t => t.Key)];

    /// <summary>The ids deleted forever.</summary>
    public IReadOnlyCollection<Guid> GoneIds => _gone;

    private bool IsLive(string month, int index)
    {
        var id = IdOf(month, index);
        return !_trashed.ContainsKey(id) && !_gone.Contains(id);
    }

    private int LiveCount(FakeMonth fake) => Enumerable.Range(0, fake.Count).Count(i => IsLive(fake.Month, i));

    private (FakeMonth Month, int Index)? Find(Guid id)
    {
        foreach (var fake in Months)
        {
            for (var i = 0; i < fake.Count; i++)
            {
                if (IdOf(fake.Month, i) == id)
                {
                    return (fake, i);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The trash routes: <c>DELETE assets/{id}</c>, <c>POST assets/{id}/restore</c>, <c>GET trash</c>,
    /// <c>DELETE trash/{id}</c> and <c>POST trash/empty</c>. Answers like the real server (204, 404, 409, 202).
    /// </summary>
    public async Task<HttpResponseMessage> TrashRequestAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (TrashRequestsFail)
        {
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }

        var segments = request.RequestUri!.AbsolutePath.Trim('/').Split('/'); // api, v1, assets|trash, [id|empty], [restore]
        var method = request.Method;

        if (method == HttpMethod.Post && segments is ["api", "v1", "assets", "trash"])
        {
            return await MoveManyAsync(request, cancellationToken);
        }

        if (method == HttpMethod.Post && segments is ["api", "v1", "assets", "restore"])
        {
            return await RestoreManyAsync(request, cancellationToken);
        }

        if (segments[2] == "assets" && segments.Length >= 4 && Guid.TryParse(segments[3], out var assetId))
        {
            if (method == HttpMethod.Delete && segments.Length == 4)
            {
                MoveRequests.Add(assetId);
                if (Find(assetId) is null || _gone.Contains(assetId))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                if (!_trashed.ContainsKey(assetId))
                {
                    _trashed[assetId] = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc).AddMinutes(_trashClock++);
                }

                if (MoveGate is { } gate)
                {
                    await gate.Task.WaitAsync(cancellationToken);
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (method == HttpMethod.Post && segments.Length == 5 && segments[4] == "restore")
            {
                RestoreRequests.Add(assetId);
                if (Find(assetId) is null || _gone.Contains(assetId))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                if (RestoreConflicts.TryGetValue(assetId, out var message))
                {
                    return Conflict(message);
                }

                _trashed.Remove(assetId);
                if (ActionGate is { } gate)
                {
                    await gate.Task.WaitAsync(cancellationToken);
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
        }

        if (segments[2] == "trash" && segments.Length == 3 && method == HttpMethod.Get)
        {
            return await TrashPageAsync(request, cancellationToken);
        }

        if (segments[2] == "trash" && segments.Length == 4 && method == HttpMethod.Delete && Guid.TryParse(segments[3], out var trashedId))
        {
            DeleteForeverRequests.Add(trashedId);
            if (!_trashed.Remove(trashedId))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound); // not in the trash: never deleted forever by this
            }

            _gone.Add(trashedId);
            if (ActionGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (segments[2] == "trash" && segments.Length == 4 && segments[3] == "empty" && method == HttpMethod.Post)
        {
            EmptyRequests++;
            var count = _trashed.Count;
            _gone.UnionWith(_trashed.Keys);
            _trashed.Clear();
            if (ActionGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = JsonContent.Create(new EmptyTrashResponse(count)) };
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <summary>The ids of every "many to the trash" request, in order.</summary>
    public List<IReadOnlyList<Guid>> MoveManyRequests { get; } = [];

    /// <summary>The ids of every "many back" request, in order.</summary>
    public List<IReadOnlyList<Guid>> RestoreManyRequests { get; } = [];

    // Answers like the real server: all known ids are in the trash after it, unknown ones are "not found".
    private async Task<HttpResponseMessage> MoveManyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var ids = (await request.Content!.ReadFromJsonAsync<AssetIdsRequest>(cancellationToken))!.Ids;
        MoveManyRequests.Add(ids);
        var known = ids.Where(id => Find(id) is not null && !_gone.Contains(id)).ToList();
        var when = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc).AddMinutes(_trashClock++);
        foreach (var id in known)
        {
            _trashed.TryAdd(id, when);
        }

        if (MoveGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new TrashManyResponse(known, [.. ids.Except(known)]) { TrashDays = 30 }),
        };
    }

    private async Task<HttpResponseMessage> RestoreManyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var ids = (await request.Content!.ReadFromJsonAsync<AssetIdsRequest>(cancellationToken))!.Ids;
        RestoreManyRequests.Add(ids);
        var bad = ids.Where(id => _gone.Contains(id) || RestoreConflicts.ContainsKey(id)).ToList();
        foreach (var id in ids.Except(bad))
        {
            _trashed.Remove(id);
        }

        if (ActionGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new RestoreManyResponse([.. ids.Except(bad)], [.. bad.Select(id => new NotRestoredAsset(id, "FileMissing"))])),
        };
    }

    private async Task<HttpResponseMessage> TrashPageAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var cursor = HttpUtility.ParseQueryString(request.RequestUri!.Query)["cursor"];
        TrashPageRequests.Add(cursor);

        // The cursor is "time_id" like on the real server: a place in the list, so removed items do not break it.
        DateTime? lastTime = null;
        var lastId = Guid.Empty;
        if (cursor is not null)
        {
            var parts = cursor.Split('_');
            if (parts.Length != 2 || !long.TryParse(parts[0], out var ticks) || !Guid.TryParseExact(parts[1], "N", out lastId))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            lastTime = new DateTime(ticks, DateTimeKind.Utc);
        }

        var sorted = _trashed
            .OrderByDescending(t => t.Value).ThenByDescending(t => t.Key)
            .Where(t => lastTime is null || t.Value < lastTime || (t.Value == lastTime && t.Key.CompareTo(lastId) < 0))
            .ToList();
        var page = sorted.Take(TrashPageSize).ToList();
        var next = sorted.Count > page.Count ? $"{page[^1].Value.Ticks}_{page[^1].Key:N}" : null;
        var response = new TrashPageResponse(
            [.. page.Select(t =>
            {
                var (fake, index) = Find(t.Key)!.Value;
                return new TrashItem(Item(fake, index), t.Value, DaysLeft);
            })],
            next,
            _trashed.Count,
            TrashDays: 30);

        if (TrashGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
    }

    private static HttpResponseMessage Conflict(string title) =>
        new(HttpStatusCode.Conflict)
        {
            Content = new StringContent(
                $$"""{"title":"{{title}}","status":409}""",
                new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json")),
        };

    /// <summary>The small-thumbnail link the pretend server gives to photo number <paramref name="index"/> of a month.</summary>
    public static string SmallLink(string month, int index) => $"/api/v1/files/{IdOf(month, index):N}/small?sig=fake";

    /// <summary>The preview link the pretend server gives to photo number <paramref name="index"/> of a month.</summary>
    public static string PreviewLink(string month, int index) => $"/api/v1/files/{IdOf(month, index):N}/preview?sig=fake";

    private static AssetSummary Item(FakeMonth fake, int index)
    {
        var id = IdOf(fake.Month, index);
        var isVideo = index < fake.Videos;
        var isReady = isVideo ? index < fake.VideosWithPoster : index >= fake.Videos + fake.Pending;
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
