using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace PhotoLibrary.Server.Uploads;

/// <summary>
/// The id of one upload, made by the server: "&lt;owner id&gt;-&lt;random&gt;", 32 + 1 + 32 lower-case hex characters.
/// <list type="bullet">
/// <item>The owner id is inside, so the server can check "is this your upload?" without a database table.</item>
/// <item>The random part cannot be guessed.</item>
/// <item>The id is also the file name in uploads/tmp, so the strict format means a client can never send
/// an id like "../../x" that points outside that folder.</item>
/// </list>
/// </summary>
public static class UploadFileId
{
    private const int PartLength = 32;
    private const int Length = PartLength + 1 + PartLength;

    /// <summary>A new id for an upload by <paramref name="ownerId"/>.</summary>
    public static string Create(Guid ownerId) =>
        $"{ownerId:N}-{RandomNumberGenerator.GetHexString(PartLength, lowercase: true)}";

    /// <summary>True if the id has exactly the right form.</summary>
    public static bool IsValid([NotNullWhen(true)] string? id) =>
        id is { Length: Length }
        && id[PartLength] == '-'
        && id.AsSpan(0, PartLength).ContainsAnyExcept(HexChars) is false
        && id.AsSpan(PartLength + 1).ContainsAnyExcept(HexChars) is false;

    /// <summary>Reads the owner from an id. False if the id is not valid.</summary>
    public static bool TryGetOwner(string? id, out Guid ownerId)
    {
        ownerId = Guid.Empty;
        return IsValid(id) && Guid.TryParseExact(id.AsSpan(0, PartLength), "N", out ownerId);
    }

    private static ReadOnlySpan<char> HexChars => "0123456789abcdef";
}
