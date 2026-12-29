namespace PhotoLibrary.Backup.Phone;

/// <summary>
/// One photo or video on the phone, as the phone's photo list reports it. On Android (task 3.8) this comes from
/// MediaStore; in tests and check 3.7 it comes from a folder of files (<see cref="FolderPhoneMedia"/>).
/// </summary>
/// <param name="Id">Stays the same for the same item (MediaStore's id). The key of the backup list.</param>
/// <param name="FileName">The name shown to the person. It is only a label: it never chooses a folder.</param>
/// <param name="MimeType">For example <c>image/jpeg</c>.</param>
/// <param name="SizeBytes">Size of the original file.</param>
/// <param name="ModifiedUnixMs">Last modified date, in milliseconds since 1970 (UTC).</param>
/// <param name="Generation">MediaStore GENERATION_MODIFIED (Android 11+); null on Android 10. It changes whenever the item is changed.</param>
/// <param name="IsPending">MediaStore IS_PENDING: the item is still being recorded or written. It is skipped for now.</param>
/// <param name="TakenUnixMs">MediaStore DATE_TAKEN in milliseconds since 1970 (UTC), or null when the phone does not know it (task 3.8).
/// It is sent to the server as the upload's date, so a photo without a date of its own (a WhatsApp picture, a screenshot) gets this one.
/// It is NOT part of "is this the same file": when only this date changes, nothing is read or sent again.</param>
/// <param name="Folder">MediaStore RELATIVE_PATH, for example <c>DCIM/Camera/</c> (task 5.2): only for the backup choice, never to choose a folder
/// on the server. Null when the list does not say.</param>
/// <param name="Bucket">MediaStore BUCKET_DISPLAY_NAME, the "album" a gallery shows, or null.</param>
public sealed record PhoneItem(
    string Id,
    string FileName,
    string MimeType,
    long SizeBytes,
    long ModifiedUnixMs,
    long? Generation,
    bool IsPending,
    long? TakenUnixMs = null,
    string? Folder = null,
    string? Bucket = null);
