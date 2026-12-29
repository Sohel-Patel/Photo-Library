namespace PhotoLibrary.Backup.Phone;

/// <summary>
/// How the backup list writes down where an item is (task 5.2c): the volume and MediaStore's RELATIVE_PATH in one text, for example
/// <c>external_primary:DCIM/Camera/</c>. It is only for the backup choice and the "not backed up" summary; it never chooses a folder on the server.
/// </summary>
public static class PhoneFolders
{
    /// <summary>The text for the list, or null when the phone does not say the folder. Without a volume in the item id it is the folder alone.</summary>
    public static string? Saved(PhoneItem item) =>
        item.Folder is null ? null
        : MediaStoreRules.TryParseItemId(item.Id, out var volume, out _) ? $"{volume}:{item.Folder}"
        : item.Folder;

    /// <summary>
    /// The album a gallery shows for a saved folder: the last folder name ("WhatsApp Images"). Android's own BUCKET_DISPLAY_NAME is the same
    /// name, so it needs no column of its own. Empty when the item is in no folder, or the folder is not known.
    /// </summary>
    public static string Album(string? saved)
    {
        if (saved is null)
        {
            return "";
        }

        var colon = saved.IndexOf(':', StringComparison.Ordinal);
        return saved[(colon + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
    }
}
