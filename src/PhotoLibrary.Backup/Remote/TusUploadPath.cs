using System.Diagnostics.CodeAnalysis;

namespace PhotoLibrary.Backup.Remote;

/// <summary>
/// The one rule for the address of an upload. The server answers "201 Created" with a <c>Location</c>; the app saves it, and sends
/// the next requests (with the access token!) to it. So the app takes ONLY a plain path on the server it already talks to:
/// <c>/api/v1/uploads/&lt;id&gt;</c>. Another host, a "//host" address, a full URL, a longer path, a query, dots or an escape are all
/// refused. A path (and no host) is also what keeps an upload working when the same server gets a new address.
/// </summary>
public static class TusUploadPath
{
    public const string Prefix = "/api/v1/uploads/";

    private const int MaxIdLength = 128;

    /// <summary>True when <paramref name="location"/> is exactly <c>/api/v1/uploads/&lt;id&gt;</c> with a plain id.</summary>
    public static bool TryAccept([NotNullWhen(true)] string? location, [NotNullWhen(true)] out string? path)
    {
        path = null;
        if (location is null || !location.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var id = location.AsSpan(Prefix.Length);
        if (id.Length is 0 or > MaxIdLength)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_'))
            {
                return false;
            }
        }

        path = location;
        return true;
    }

    /// <summary>The address to give to the <see cref="HttpClient"/>: the same path without the first "/", like the app's other short paths.</summary>
    internal static Uri ToRequestUri(string acceptedPath) => new(acceptedPath.TrimStart('/'), UriKind.Relative);
}
