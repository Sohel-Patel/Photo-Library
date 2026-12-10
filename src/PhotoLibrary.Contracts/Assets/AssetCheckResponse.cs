namespace PhotoLibrary.Contracts.Assets;

/// <summary>
/// Answer of <c>POST /api/v1/assets/check</c>. Both lists are lower case, in the order the hashes were sent,
/// each hash only once.
/// </summary>
/// <param name="Missing">The hashes the server does not have yet. Upload only these files.</param>
public sealed record AssetCheckResponse(IReadOnlyList<string> Missing)
{
    /// <summary>
    /// Hashes the user deleted forever on the server (task 3.6). Do NOT upload these: the server refuses them.
    /// Added later, so an answer from an older server has no such list (it reads as empty), and an older client
    /// simply ignores it.
    /// </summary>
    public IReadOnlyList<string> DeletedOnServer { get; init; } = [];
}
