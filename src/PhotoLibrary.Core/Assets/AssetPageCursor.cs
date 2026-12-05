using System.Globalization;

namespace PhotoLibrary.Core.Assets;

/// <summary>
/// "Where the last page stopped": the time and id of the last photo on that page.
/// The next page starts with the photo right after it (older, or the same time with a smaller id).
/// </summary>
/// <remarks>
/// Why not page numbers? If a new photo is uploaded while you scroll, "page 3" would move by one photo,
/// and you would see a photo twice or miss one. A cursor points at a photo, so that cannot happen.
/// The id is needed too, because many photos can have exactly the same time (burst shots).
/// </remarks>
public sealed record AssetPageCursor(DateTime TakenAtUtc, Guid Id)
{
    /// <summary>
    /// The cursor as text for the URL, for example "639000000000000000_3f2a...". Only digits, letters and "_",
    /// so it is safe in a URL. Clients should not read it; they only send it back.
    /// </summary>
    public string ToText() =>
        string.Create(CultureInfo.InvariantCulture, $"{TakenAtUtc.Ticks}_{Id:N}");

    /// <summary>Reads a cursor made by <see cref="ToText"/>. Returns false for anything else.</summary>
    public static bool TryParse(string? text, out AssetPageCursor? cursor)
    {
        cursor = null;
        var parts = text?.Split('_');
        if (parts is not { Length: 2 }
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTime.MaxValue.Ticks
            || !Guid.TryParseExact(parts[1], "N", out var id))
        {
            return false;
        }

        cursor = new AssetPageCursor(new DateTime(ticks, DateTimeKind.Utc), id);
        return true;
    }
}
