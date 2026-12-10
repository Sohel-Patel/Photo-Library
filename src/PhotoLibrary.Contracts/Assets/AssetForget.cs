using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Assets;

/// <summary>
/// Body of <c>POST /api/v1/assets/deleted/forget</c> (task 3.6b): the SHA-256 hashes (64 hex characters each) of
/// photos the user deleted forever on the server and now wants to back up again. Same rules as the check.
/// </summary>
public sealed class AssetForgetRequest
{
    [Required]
    public List<string> Hashes { get; init; } = [];
}

/// <summary>Answer of <c>POST /api/v1/assets/deleted/forget</c>.</summary>
/// <param name="Forgotten">How many remembered fingerprints were removed. A hash that was not remembered adds 0.</param>
public sealed record AssetForgetResponse(int Forgotten);
