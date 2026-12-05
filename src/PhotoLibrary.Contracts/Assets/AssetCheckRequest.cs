using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Assets;

/// <summary>
/// Body of <c>POST /api/v1/assets/check</c>: the SHA-256 hashes (64 hex characters each)
/// of photos on the phone. The server answers which ones it does not have yet.
/// </summary>
public sealed class AssetCheckRequest
{
    [Required]
    public List<string> Hashes { get; init; } = [];
}
