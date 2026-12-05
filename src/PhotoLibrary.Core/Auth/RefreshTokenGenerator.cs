using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace PhotoLibrary.Core.Auth;

/// <summary>
/// Makes refresh tokens and their hashes. The client keeps the token; the database keeps
/// only the hash. So a stolen copy of the database cannot be used to log in.
/// </summary>
public static class RefreshTokenGenerator
{
    /// <summary>A new random token: 32 random bytes as URL-safe text (43 characters).</summary>
    public static string Create() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// SHA-256 of the token, as 64 lowercase hex characters. A plain hash (no salt) is fine here:
    /// the token is fully random, so it cannot be guessed like a password.
    /// </summary>
    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
