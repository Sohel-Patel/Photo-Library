using System.Globalization;

namespace PhotoLibrary.Backup.Phone;

/// <summary>
/// The rules behind Android's photo list (MediaStore, task 3.8b), as plain C# so they are tested on the PC: the item id, and how one row
/// of the list becomes a <see cref="PhoneItem"/>. The Android project only runs the query and hands the numbers over.
/// </summary>
public static class MediaStoreRules
{
    /// <summary>MediaStore's MEDIA_TYPE_IMAGE.</summary>
    public const int MediaTypeImage = 1;

    /// <summary>MediaStore's MEDIA_TYPE_VIDEO.</summary>
    public const int MediaTypeVideo = 3;

    /// <summary>What is used when MediaStore has no type for a file.</summary>
    public const string UnknownMimeType = "application/octet-stream";

    /// <summary>The first Android version (R, 11) that has GENERATION_MODIFIED and the trash.</summary>
    public const int FirstApiWithGeneration = 30;

    /// <summary>The id of an item: "external_primary/1234" (the volume and MediaStore's own _ID). The same item always gets the same id.</summary>
    public static string ItemId(string volume, long id) => string.Create(CultureInfo.InvariantCulture, $"{volume}/{id}");

    /// <summary>Reads an item id back. False for anything that is not "volume/number" (the engine never makes up ids, but a list file could be damaged).</summary>
    public static bool TryParseItemId(string itemId, out string volume, out long id)
    {
        volume = "";
        id = 0;
        var slash = itemId.LastIndexOf('/');
        if (slash <= 0 || slash == itemId.Length - 1)
        {
            return false;
        }

        var name = itemId[..slash];
        if (name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')) || !long.TryParse(itemId[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out id))
        {
            return false;
        }

        volume = name;
        return true;
    }

    /// <summary>
    /// One row of the photo list as a <see cref="PhoneItem"/>. MediaStore gives the modified date in SECONDS and the date taken in
    /// milliseconds (or nothing, or 0, when it does not know it). <paramref name="isPending"/> is the IS_PENDING column (1 = still being written).
    /// <paramref name="folder"/> is RELATIVE_PATH and <paramref name="bucket"/> is BUCKET_DISPLAY_NAME (task 5.2).
    /// </summary>
    public static PhoneItem ToItem(string volume, long id, string? displayName, string? mimeType, long sizeBytes, long modifiedSeconds, long? dateTakenMs, long? generation, bool isPending, string? folder = null, string? bucket = null) =>
        new(
            Id: ItemId(volume, id),
            FileName: string.IsNullOrWhiteSpace(displayName) ? $"item-{id}" : displayName,
            MimeType: string.IsNullOrWhiteSpace(mimeType) ? UnknownMimeType : mimeType,
            SizeBytes: Math.Max(0, sizeBytes),
            ModifiedUnixMs: modifiedSeconds * 1000,
            Generation: generation,
            IsPending: isPending,
            TakenUnixMs: dateTakenMs is > 0 ? dateTakenMs : null,
            Folder: folder,
            Bucket: bucket);

    /// <summary>The columns to ask MediaStore for. GENERATION_MODIFIED does not exist before Android 11, and asking for it would fail the whole query.</summary>
    public static IReadOnlyList<string> Columns(int apiLevel)
    {
        List<string> columns = ["_id", "_display_name", "mime_type", "_size", "date_modified", "datetaken", "is_pending", "relative_path", "bucket_display_name"];
        if (apiLevel >= FirstApiWithGeneration)
        {
            columns.Add("generation_modified");
        }

        return columns;
    }
}
