namespace PhotoLibrary.Backup.Storage;

/// <summary>One album of the phone and how many items it has ("WhatsApp Images", 1,203). Never a file name.</summary>
/// <param name="Name">The album's name, or empty for items that are in no folder.</param>
public sealed record AlbumCount(string Name, int Count)
{
    /// <summary>Counts the albums (one entry per item), the biggest first. The same name on the phone and on the SD card is one album.</summary>
    public static IReadOnlyList<AlbumCount> Of(IEnumerable<string> albumOfEachItem) =>
        [.. albumOfEachItem
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AlbumCount(g.Key, g.Count()))
            .OrderByDescending(a => a.Count)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
}

/// <summary>The items on the phone, split by the backup choice (task 5.2), as the last scan marked them.</summary>
/// <param name="Inside">Items the choice takes.</param>
/// <param name="Outside">Items it does not take, also those the server already has.</param>
/// <param name="NotBackedUpAlbums">The albums of the items outside that the server does not have.</param>
public sealed record ChoiceCounts(int Inside, int Outside, IReadOnlyList<AlbumCount> NotBackedUpAlbums);
