namespace PhotoLibrary.Contracts.Timeline;

/// <summary>
/// How many photos and videos one month has.
/// </summary>
/// <param name="Month">The month as <c>yyyy-MM</c>, for example <c>2026-12</c>. It is the local month
/// (the clock time where the photo was taken), the same month as the library folder.</param>
/// <param name="Count">Photos and videos in that month, not counting the trash.</param>
public sealed record TimelineBucket(string Month, int Count);

/// <summary>
/// Answer of <c>GET /api/v1/timeline/buckets</c>: every month that has photos, newest month first.
/// Months without photos are left out.
/// </summary>
public sealed record TimelineBucketsResponse(IReadOnlyList<TimelineBucket> Buckets);
