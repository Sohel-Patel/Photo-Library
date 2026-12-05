namespace PhotoLibrary.Core.Assets;

/// <summary>
/// Checks SHA-256 hashes sent by a client. We always store a hash as 64 lower-case
/// hex characters, so "ABC..." and "abc..." are the same photo.
/// </summary>
public static class Sha256Hash
{
    /// <summary>A SHA-256 hash is 32 bytes = 64 hex characters.</summary>
    public const int Length = 64;

    /// <summary>
    /// Returns true if <paramref name="value"/> is a valid hash, and gives it back in lower case.
    /// Spaces around the hash are ignored.
    /// </summary>
    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = "";
        var trimmed = value?.Trim();
        if (trimmed is null || trimmed.Length != Length || !trimmed.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        normalized = trimmed.ToLowerInvariant();
        return true;
    }
}
