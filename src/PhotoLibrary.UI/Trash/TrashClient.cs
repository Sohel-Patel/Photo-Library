using System.Net.Http.Json;
using PhotoLibrary.Contracts.Trash;
using PhotoLibrary.UI.Setup;
using PhotoLibrary.UI.Timeline;

namespace PhotoLibrary.UI.Trash;

/// <summary>
/// The API calls of the trash: move to the trash, restore, the trash list, delete forever, empty the trash.
/// Every call gives an <see cref="ApiOutcome"/>: a call that cannot reach the server does not throw.
/// The file links in the trash list are checked by <paramref name="fileLinks"/> (see <see cref="FileLinks"/>);
/// none given: the default check (links stay app-origin, links to other hosts are dropped).
/// </summary>
public sealed class TrashClient(HttpClient http, FileLinks? fileLinks = null)
{
    private readonly FileLinks _links = fileLinks ?? FileLinks.Default;

    /// <summary>Moves a photo or video to the trash. Nothing is deleted yet: it can be restored for 30 days.</summary>
    public Task<ApiOutcome<Unit>> MoveToTrashAsync(Guid assetId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(() => http.DeleteAsync($"api/v1/assets/{assetId:D}", cancellationToken), cancellationToken);

    /// <summary>Brings an item back from the trash. The server answers 409 when it is being deleted forever or its file is gone.</summary>
    public Task<ApiOutcome<Unit>> RestoreAsync(Guid assetId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(
            () => http.PostAsync($"api/v1/assets/{assetId:D}/restore", content: null, cancellationToken), cancellationToken);

    /// <summary>Moves many items to the trash in one request (task 5.1). The answer says which are there now and which the server does not know.</summary>
    public Task<ApiOutcome<TrashManyResponse>> MoveManyToTrashAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<TrashManyResponse>(
            () => http.PostAsJsonAsync("api/v1/assets/trash", new AssetIdsRequest { Ids = [.. assetIds] }, cancellationToken), cancellationToken);

    /// <summary>Brings many items back from the trash in one request. The answer says which could not come back, and why.</summary>
    public Task<ApiOutcome<RestoreManyResponse>> RestoreManyAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<RestoreManyResponse>(
            () => http.PostAsJsonAsync("api/v1/assets/restore", new AssetIdsRequest { Ids = [.. assetIds] }, cancellationToken), cancellationToken);

    /// <summary>One page of the trash, the item moved there last first. No cursor: the first page.</summary>
    public async Task<ApiOutcome<TrashPageResponse>> GetPageAsync(string? cursor, CancellationToken cancellationToken)
    {
        var url = "api/v1/trash" + (string.IsNullOrEmpty(cursor) ? "" : $"?cursor={Uri.EscapeDataString(cursor)}");
        var outcome = await ApiOutcome.SendAsync<TrashPageResponse>(() => http.GetAsync(url, cancellationToken), cancellationToken);
        return outcome.WithValue(_links.Complete);
    }

    /// <summary>Deletes one item of the trash forever. It cannot be undone.</summary>
    public Task<ApiOutcome<Unit>> DeleteForeverAsync(Guid assetId, CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<Unit>(() => http.DeleteAsync($"api/v1/trash/{assetId:D}", cancellationToken), cancellationToken);

    /// <summary>Deletes everything in the trash forever. The server answers at once; the files go in the background.</summary>
    public Task<ApiOutcome<EmptyTrashResponse>> EmptyAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<EmptyTrashResponse>(
            () => http.PostAsync("api/v1/trash/empty", content: null, cancellationToken), cancellationToken);
}
