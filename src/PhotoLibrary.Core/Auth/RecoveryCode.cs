using System.Security.Cryptography;
using System.Text;

namespace PhotoLibrary.Core.Auth;

/// <summary>
/// The admin's recovery code (task 4.10): 20 random letters and digits in 5 groups of 4, for example
/// <c>7K2M-QX9D-HT4R-8BNE-3WZC</c>. It is written down on paper, so it uses Crockford's base 32 alphabet: no I, L, O or U,
/// which look like 1, 1, 0 and V. 20 characters of 5 bits = 100 random bits: it cannot be guessed.
/// Only <see cref="Hash"/> of it is stored.
/// </summary>
public static class RecoveryCode
{
    /// <summary>The 32 characters a code is made of.</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public const int Length = 20;

    public const int GroupLength = 4;

    /// <summary>The longest text the server accepts as a typed code (spaces and dashes included).</summary>
    public const int MaxTypedLength = 64;

    /// <summary>A new random code, already in groups (<c>XXXX-XXXX-XXXX-XXXX-XXXX</c>).</summary>
    public static string Create()
    {
        var chars = new char[Length];
        for (var i = 0; i < Length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return Format(new string(chars));
    }

    /// <summary>Puts a dash after every 4 characters of a normalised code.</summary>
    public static string Format(string normalised)
    {
        var text = new StringBuilder(normalised.Length + normalised.Length / GroupLength);
        for (var i = 0; i < normalised.Length; i++)
        {
            if (i > 0 && i % GroupLength == 0)
            {
                text.Append('-');
            }

            text.Append(normalised[i]);
        }

        return text.ToString();
    }

    /// <summary>
    /// The code as typed by a person, made plain: upper case, no spaces or dashes, and the look-alikes read the Crockford way
    /// (O → 0, I and L → 1). Null when the text cannot be a code (wrong length or a character that is not in the alphabet).
    /// </summary>
    public static string? Normalise(string? typed)
    {
        if (typed is null || typed.Length > MaxTypedLength)
        {
            return null;
        }

        var text = new StringBuilder(Length);
        foreach (var c in typed)
        {
            if (c is ' ' or '-' or '\t')
            {
                continue;
            }

            var upper = char.ToUpperInvariant(c);
            upper = upper switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                _ => upper,
            };
            if (!Alphabet.Contains(upper, StringComparison.Ordinal))
            {
                return null;
            }

            text.Append(upper);
        }

        return text.Length == Length ? text.ToString() : null;
    }

    /// <summary>
    /// SHA-256 of the normalised code, as 64 lowercase hex characters. A plain hash is enough: the code has 100 random bits
    /// (owner's answer Q2). Null when the text cannot be a code.
    /// </summary>
    public static string? Hash(string? typed) =>
        Normalise(typed) is { } plain ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plain))) : null;

    /// <summary>Compares a typed code with a stored hash in fixed time.</summary>
    public static bool Matches(string? typed, string? storedHash)
    {
        if (storedHash is null || Hash(typed) is not { } hash || hash.Length != storedHash.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(storedHash));
    }
}
