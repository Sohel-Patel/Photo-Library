namespace PhotoLibrary.Contracts.Assets;

/// <summary>
/// Answer of <c>POST /api/v1/assets/check</c>: the hashes the server does not have yet,
/// in lower case, in the order they were sent, each only once. Upload only these files.
/// </summary>
public sealed record AssetCheckResponse(IReadOnlyList<string> Missing);
