namespace PhotoLibrary.Core.Assets;

/// <summary>What a file really is, found from its first bytes: photo or video, and its MIME type.</summary>
public sealed record MediaType(AssetType Type, string MimeType);
