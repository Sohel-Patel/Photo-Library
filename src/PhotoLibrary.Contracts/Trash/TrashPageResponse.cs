using PhotoLibrary.Contracts.Assets;

namespace PhotoLibrary.Contracts.Trash;

/// <summary>One item in the trash.</summary>
/// <param name="Asset">The same summary the grid gets (with signed links, so the thumbnail can be shown).</param>
/// <param name="DeletedAtUtc">When it was moved to the trash, in UTC.</param>
/// <param name="DaysLeft">
/// Whole days before it is deleted forever, worked out with the server's clock. 0 means less than one day.
/// </param>
public sealed record TrashItem(AssetSummary Asset, DateTime DeletedAtUtc, int DaysLeft);

/// <summary>
/// Answer of <c>GET /api/v1/trash?cursor=</c>: one page of the user's trash, the item moved there last comes first.
/// </summary>
/// <param name="NextCursor">Send this as <c>cursor</c> to get the next page. Null on the last page.</param>
/// <param name="TotalCount">How many items the whole trash has (all pages).</param>
/// <param name="TrashDays">Items are deleted forever this many days after they were moved to the trash.</param>
public sealed record TrashPageResponse(
    IReadOnlyList<TrashItem> Items,
    string? NextCursor,
    int TotalCount,
    int TrashDays);

/// <summary>
/// Answer of <c>POST /api/v1/trash/empty</c>. The items are marked at once (they are gone from the trash list);
/// the server deletes their files in the background.
/// </summary>
/// <param name="Count">How many items will be deleted forever.</param>
public sealed record EmptyTrashResponse(int Count);
