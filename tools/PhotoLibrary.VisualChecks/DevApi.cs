using System.Net.Http.Headers;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Timeline;
using PhotoLibrary.Contracts.Trash;

namespace PhotoLibrary.VisualChecks;

/// <summary>A problem the user must fix (login failed, server not running). Shown without a stack trace.</summary>
public class VisualCheckException(string message) : Exception(message);

/// <summary>Talks to the server's API with an access token, to find things for the checks to open.</summary>
public sealed class DevApi
{
    private readonly HttpClient _http;

    private DevApi(HttpClient http) => _http = http;

    /// <summary>Logs in with the dev login. The error message never contains the user name or password.</summary>
    public static async Task<DevApi> LoginAsync(HttpClient http, DevCredentials credentials, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/auth/login",
            new LoginRequest { UserName = credentials.UserName, Password = credentials.Password, DeviceName = "Visual checks" },
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new VisualCheckException(
                $"Login failed ({(int)response.StatusCode}). Check {DevCredentials.UserVariable} and {DevCredentials.PasswordVariable} (an admin call also {DevCredentials.AdminUserVariable}, default {DevCredentials.DefaultAdminUserName}; the dev library must have been converted once by tools/PhotoLibrary.DevDataConvert).");
        }

        var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
            ?? throw new VisualCheckException("The login answer was empty.");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return new DevApi(http);
    }

    /// <summary>
    /// Logs in as the dev ADMIN (PL_DEV_ADMIN_USER, same password) for <c>admin/...</c> calls (library report, phone addresses) on a server that
    /// holds a copy of the dev library. The member's <see cref="DevApi"/> is used for everything else. Has its own connection.
    /// </summary>
    public static async Task<DevApi> LoginAsAdminAsync(Uri address, DevCredentials credentials, CancellationToken cancellationToken)
    {
        var http = new HttpClient { BaseAddress = address };
        try
        {
            return await LoginAsync(http, credentials.Admin, cancellationToken);
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    /// <summary>Every month that has photos, newest first, with its number of photos and videos.</summary>
    public async Task<IReadOnlyList<TimelineBucket>> GetBucketsAsync(CancellationToken cancellationToken)
    {
        var answer = await _http.GetFromJsonAsync<TimelineBucketsResponse>("api/v1/timeline/buckets", cancellationToken);
        return answer?.Buckets ?? [];
    }

    /// <summary>Every month that has photos, newest first.</summary>
    public async Task<IReadOnlyList<string>> GetMonthsAsync(CancellationToken cancellationToken)
    {
        var answer = await _http.GetFromJsonAsync<TimelineBucketsResponse>("api/v1/timeline/buckets", cancellationToken);
        return answer?.Buckets.Select(bucket => bucket.Month).ToList() ?? [];
    }

    /// <summary>Only the first page of one month (to see how big a page is, and whether the month has more than one).</summary>
    public async Task<AssetPageResponse> GetFirstPageAsync(string month, CancellationToken cancellationToken) =>
        await _http.GetFromJsonAsync<AssetPageResponse>($"api/v1/assets?month={Uri.EscapeDataString(month)}", cancellationToken)
        ?? throw new VisualCheckException($"The asset list for {month} was empty.");

    /// <summary>The small-thumbnail link (signed by this server) of the newest photo that has one, or null.</summary>
    public async Task<string?> FindSmallThumbnailLinkAsync(CancellationToken cancellationToken)
    {
        foreach (var month in await GetMonthsAsync(cancellationToken))
        {
            var page = await GetFirstPageAsync(month, cancellationToken);
            if (page.Items.FirstOrDefault(item => item.Urls.Small is not null)?.Urls.Small is { } link)
            {
                return link;
            }
        }

        return null;
    }

    /// <summary>The whole trash (every page), newest deleted first, and the count the server reports.</summary>
    public async Task<(IReadOnlyList<TrashItem> Items, int TotalCount)> GetTrashAsync(CancellationToken cancellationToken)
    {
        var all = new List<TrashItem>();
        var total = 0;
        string? cursor = null;
        do
        {
            var url = "api/v1/trash" + (cursor is null ? "" : $"?cursor={Uri.EscapeDataString(cursor)}");
            var page = await _http.GetFromJsonAsync<TrashPageResponse>(url, cancellationToken)
                ?? throw new VisualCheckException("The trash list was empty.");
            all.AddRange(page.Items);
            total = page.TotalCount;
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        return (all, total);
    }

    /// <summary>Moves one item to the trash (the same call as the viewer's Delete). Used to fill the trash quickly.</summary>
    public async Task MoveToTrashAsync(Guid assetId, CancellationToken cancellationToken)
    {
        using var response = await _http.DeleteAsync($"api/v1/assets/{assetId:D}", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new VisualCheckException($"Moving {assetId:D} to the trash failed ({(int)response.StatusCode}).");
        }
    }

    /// <summary>Brings one item back from the trash (the same call as the Trash page's Restore).</summary>
    public async Task RestoreAsync(Guid assetId, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsync($"api/v1/assets/{assetId:D}/restore", content: null, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new VisualCheckException($"Restoring {assetId:D} failed ({(int)response.StatusCode}).");
        }
    }

    /// <summary>The duplicate check of the phone (<c>assets/check</c>): which of these hashes are missing, which were deleted forever.</summary>
    public async Task<AssetCheckResponse> CheckAssetsAsync(IEnumerable<string> hashes, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsJsonAsync("api/v1/assets/check", new AssetCheckRequest { Hashes = [.. hashes] }, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AssetCheckResponse>(cancellationToken)
            ?? throw new VisualCheckException("The check answer was empty.");
    }

    /// <summary>"Forget" (task 3.6b): the server drops its memory of these deleted photos. Gives the number it really removed.</summary>
    public async Task<int> ForgetDeletedAsync(IEnumerable<string> hashes, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsJsonAsync("api/v1/assets/deleted/forget", new AssetForgetRequest { Hashes = [.. hashes] }, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AssetForgetResponse>(cancellationToken))?.Forgotten
            ?? throw new VisualCheckException("The forget answer was empty.");
    }

    /// <summary>The library report (counts, thumbnail status, failed items with their reason). The dev user must be an admin.</summary>
    public async Task<LibraryReportResponse> GetLibraryReportAsync(CancellationToken cancellationToken) =>
        await _http.GetFromJsonAsync<LibraryReportResponse>("api/v1/admin/library-report", cancellationToken)
        ?? throw new VisualCheckException("The library report was empty.");

    /// <summary>The addresses a phone can use to reach this server (admin only): this computer's network addresses with the port.</summary>
    public async Task<PhoneAddressesResponse> GetPhoneAddressesAsync(CancellationToken cancellationToken) =>
        await _http.GetFromJsonAsync<PhoneAddressesResponse>("api/v1/admin/phone-addresses", cancellationToken)
        ?? throw new VisualCheckException("The phone addresses answer was empty.");

    /// <summary>Saves the ORIGINAL file of an item (its signed link) to <paramref name="file"/>. A read: nothing changes on the server.</summary>
    public async Task DownloadOriginalAsync(AssetSummary asset, string file, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(asset.Urls.Original, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var target = File.Create(file);
        await response.Content.CopyToAsync(target, cancellationToken);
    }

    /// <summary>All photos and videos of one month (every page), newest first.</summary>
    public async Task<IReadOnlyList<AssetSummary>> GetMonthAsync(string month, CancellationToken cancellationToken)
    {
        var all = new List<AssetSummary>();
        string? cursor = null;
        do
        {
            var url = $"api/v1/assets?month={Uri.EscapeDataString(month)}"
                + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            var page = await _http.GetFromJsonAsync<AssetPageResponse>(url, cancellationToken)
                ?? throw new VisualCheckException($"The asset list for {month} was empty.");
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        return all;
    }
}
