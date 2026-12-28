using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Trash;

/// <summary>
/// Body of <c>POST /api/v1/assets/trash</c> and <c>POST /api/v1/assets/restore</c> (task 5.1): the ids of the items to change,
/// 1 to <c>MaxAssetsPerChange</c> of them (see <c>TimelineBucketsResponse</c>). An id that is sent twice counts once.
/// </summary>
public sealed class AssetIdsRequest
{
    [Required]
    public List<Guid> Ids { get; init; } = [];
}

/// <summary>Answer of <c>POST /api/v1/assets/trash</c>. Both lists are in the order the ids were sent, each id once.</summary>
/// <param name="InTrash">These are in the trash now (also the ones that were there already).</param>
/// <param name="NotFound">The user has no such items. The server does not say if they belong to somebody else.</param>
public sealed record TrashManyResponse(IReadOnlyList<Guid> InTrash, IReadOnlyList<Guid> NotFound)
{
    /// <summary>Items are deleted forever this many days after they were moved to the trash (the app says it when Undo does not work).</summary>
    public int TrashDays { get; init; }
}

/// <summary>Answer of <c>POST /api/v1/assets/restore</c>. Both lists are in the order the ids were sent, each id once.</summary>
/// <param name="Restored">These are in the timeline now (also the ones that were not in the trash).</param>
/// <param name="NotRestored">These could not come back, each with its reason. They do not stop the others.</param>
public sealed record RestoreManyResponse(IReadOnlyList<Guid> Restored, IReadOnlyList<NotRestoredAsset> NotRestored);

/// <summary>One item that could not come back from the trash.</summary>
/// <param name="Reason">
/// "NotFound" (the user has no such item), "DeletingForever" (deleting it forever has begun) or "FileMissing" (its file is gone).
/// </param>
public sealed record NotRestoredAsset(Guid Id, string Reason);
