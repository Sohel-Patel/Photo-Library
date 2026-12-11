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
public sealed record PhoneItem(
    string Id,
    string FileName,
    string MimeType,
    long SizeBytes,
    long ModifiedUnixMs,
    long? Generation,
    bool IsPending);
