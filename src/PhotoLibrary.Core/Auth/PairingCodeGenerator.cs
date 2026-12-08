using System.Buffers.Text;
using System.Security.Cryptography;

namespace PhotoLibrary.Core.Auth;

/// <summary>
/// Makes the one-time pairing codes of the QR code and their hashes. Nobody types a code, so it can be long:
/// 128 random bits cannot be guessed. The database keeps only the hash.
/// </summary>
public static class PairingCodeGenerator
{
    /// <summary>The length of a code: 16 random bytes as URL-safe text.</summary>
    public const int CodeLength = 22;

    /// <summary>A new random code: 128 bits as 22 URL-safe characters (letters, digits, "-" and "_").</summary>
    public static string Create() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));

    /// <summary>True when the text looks like a code made by <see cref="Create"/>. A cheap check before the database is asked.</summary>
    public static bool LooksValid(string? code) =>
        code is { Length: CodeLength } && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>SHA-256 of the code as 64 lowercase hex characters (same hash as the refresh token: the code is fully random).</summary>
    public static string Hash(string code) => RefreshTokenGenerator.Hash(code);
}
