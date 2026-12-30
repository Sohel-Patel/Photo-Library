using System.Security.Cryptography;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// The server at an encrypted address showed ANOTHER key than the saved one. The connection ended in the handshake: no request, no login and
/// no file name was sent (task 5.4c).
/// </summary>
public sealed class WrongServerKeyException(Exception? inner = null) : HttpRequestException(ServerKeyPin.WrongKeyText, inner);

/// <summary>
/// "Is this the key of my server?" (task 5.4c). Pure code. A server's certificate is only a wrapper around its public key: the name, the dates and
/// who signed it say nothing here, because the server makes it by itself. Only the key counts, and only a server that has the private half can
/// finish the handshake with it.
/// </summary>
public static class ServerKeyPin
{
    /// <summary>
    /// The words that the handler of the phone puts into its refusal. Android wraps the refusal in its own exceptions; <see cref="ServerKeyRouter"/>
    /// knows it again by these words.
    /// </summary>
    public const string WrongKeyText = "The server showed another key than the saved one.";

    // A P-256 public key as the server saves it (SubjectPublicKeyInfo) always starts with these 27 bytes; the 64 bytes of the point follow.
    private static readonly byte[] P256Start = Convert.FromHexString("3059301306072A8648CE3D020106082A8648CE3D03010703420004");

    private const int P256Length = 91;

    /// <summary>True when <paramref name="shown"/> (the key in the server's OWN certificate, the first one it sent) is exactly the saved key.</summary>
    public static bool IsSame(string savedKey, byte[]? shown)
    {
        if (shown is null || !IsUsable(shown))
        {
            return false;
        }

        var saved = new byte[P256Length];
        return Convert.TryFromBase64String(savedKey, saved, out var length)
            && length == P256Length
            && CryptographicOperations.FixedTimeEquals(saved, shown);
    }

    /// <summary>True for the only kind of key that a PhotoLibrary server has.</summary>
    public static bool IsUsable(byte[] key) => key.Length == P256Length && key.AsSpan(0, P256Start.Length).SequenceEqual(P256Start);
}
