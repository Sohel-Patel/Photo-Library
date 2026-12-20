using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PhotoLibrary.Core.Auth;

/// <summary>Which file of an asset a signed link opens.</summary>
public enum FileUrlKind
{
    Small,
    Preview,
    Original,
}

/// <summary>
/// Everything a signed link promises: this file of this asset, for this owner, until this time.
/// The signature covers all of it, so changing any part makes the link stop working.
/// </summary>
/// <param name="Version">The asset's ThumbVersion for thumbnails; always 0 for originals.</param>
/// <param name="ExpiresAtUnix">When the link stops working, in seconds since 1970-01-01 UTC.</param>
/// <param name="Epoch">The owner's "sign-out epoch" (task 4.6d): 0 until the account was signed out or turned off, then a new number every time. It is part of the signature, so every link made before a sign-out stops working, and links made after it work (the expiry alone cannot tell them apart: links of one time block are identical).</param>
public readonly record struct FileUrlClaim(FileUrlKind Kind, Guid AssetId, Guid OwnerId, int Version, long ExpiresAtUnix, long Epoch = 0);

/// <summary>
/// Makes and checks the signatures of file links. An img or video tag cannot send a Bearer token,
/// so the link itself carries the proof: an HMAC-SHA256 made with a key only the server knows.
/// </summary>
public static class FileUrlSigner
{
    /// <summary>256 bits, the size of an HMAC-SHA256 result.</summary>
    public const int KeySizeBytes = 32;

    /// <summary>
    /// A fixed label for the key derivation. Changing it makes a different key, so all old links stop working.
    /// </summary>
    private static readonly byte[] KeyLabel = "PhotoLibrary file URLs v1"u8.ToArray();

    /// <summary>
    /// Makes the link key from the server's token signing key (HKDF). Same secret, but a separate key for
    /// a separate job: a file link signature can never be used as an access token, or the other way round.
    /// </summary>
    public static byte[] DeriveKey(byte[] serverKey) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, serverKey, KeySizeBytes, salt: [], info: KeyLabel);

    /// <summary>The signature as URL-safe text (43 characters).</summary>
    public static string Sign(byte[] key, FileUrlClaim claim) =>
        Base64Url.EncodeToString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(TextToSign(claim))));

    /// <summary>
    /// True only if <paramref name="signature"/> was made by <see cref="Sign"/> with the same key and the same
    /// claim, and the link has not expired at <paramref name="now"/>.
    /// </summary>
    public static bool IsValid(byte[] key, FileUrlClaim claim, string? signature, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(signature) || now.ToUnixTimeSeconds() >= claim.ExpiresAtUnix)
        {
            return false;
        }

        // FixedTimeEquals takes the same time wherever the first wrong character is. A normal "==" stops at the
        // first difference, and an attacker could measure that to guess a signature one character at a time.
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(Sign(key, claim)),
            Encoding.UTF8.GetBytes(signature));
    }

    /// <summary>
    /// The expiry for a link made at <paramref name="now"/>. Time is cut into blocks of <paramref name="lifetime"/>,
    /// and the link expires at the end of the block after the current one. So all links made in the same block are
    /// exactly the same (the browser cache can reuse them), and each one works for at least
    /// <paramref name="lifetime"/> and at most twice <paramref name="lifetime"/>.
    /// </summary>
    public static long ExpiryFor(DateTimeOffset now, TimeSpan lifetime)
    {
        var blockSeconds = (long)lifetime.TotalSeconds;
        if (blockSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), lifetime, "The lifetime must be at least one second.");
        }

        var currentBlock = now.ToUnixTimeSeconds() / blockSeconds;
        return (currentBlock + 2) * blockSeconds;
    }

    /// <summary>For example "Small|3f2a...|9c1b...|2|1765000000". Same text for the same claim, on every computer.</summary>
    private static string TextToSign(FileUrlClaim claim) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{claim.Kind}|{claim.AssetId:N}|{claim.OwnerId:N}|{claim.Version}|{claim.ExpiresAtUnix}|{claim.Epoch}");
}
