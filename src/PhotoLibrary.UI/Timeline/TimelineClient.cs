using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Timeline;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Timeline;

/// <summary>
/// The API calls of the photo grid. Every call gives an <see cref="ApiOutcome"/>: a call that cannot reach
/// the server does not throw, so the grid can show a message and a "Try again" button.
/// The file links in an answer are checked by <paramref name="fileLinks"/> (see <see cref="FileLinks"/>);
/// none given: the default check (links stay app-origin, links to other hosts are dropped).
/// </summary>
public sealed class TimelineClient(HttpClient http, FileLinks? fileLinks = null)
{
    private readonly FileLinks _links = fileLinks ?? FileLinks.Default;

    /// <summary>Every month that has photos, newest month first, with its number of photos and videos.</summary>
    public Task<ApiOutcome<TimelineBucketsResponse>> GetBucketsAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<TimelineBucketsResponse>(
            () => http.GetAsync("api/v1/timeline/buckets", cancellationToken), cancellationToken);

    /// <summary>
    /// One page of a month (<c>yyyy-MM</c>), newest first. Pass no cursor for the first page, and the
    /// <c>NextCursor</c> of the page before for the next one.
    /// </summary>
    public async Task<ApiOutcome<AssetPageResponse>> GetPageAsync(string month, string? cursor, CancellationToken cancellationToken)
    {
        var url = $"api/v1/assets?month={Uri.EscapeDataString(month)}"
            + (string.IsNullOrEmpty(cursor) ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
        var outcome = await ApiOutcome.SendAsync<AssetPageResponse>(() => http.GetAsync(url, cancellationToken), cancellationToken);
        return outcome.WithValue(_links.Complete);
    }
}
