namespace PhotoLibrary.Backup.Phone;

/// <summary>
/// What the backup engine needs from the phone. Task 3.8 writes the Android version (MediaStore). Tests and
/// check 3.7 use <see cref="FolderPhoneMedia"/>, a folder of files that can pretend to be a phone.
/// </summary>
public interface IPhoneMedia
{
    /// <summary>
    /// False when the phone does not give the ORIGINAL files (for example the photo location permission is missing, so
    /// Android would hand over copies without the location). The engine then refuses to start: a backup of
    /// changed copies is not a backup.
    /// </summary>
    bool ReadsOriginals { get; }

    /// <summary>Every photo and video on the phone, pending ones included (each has <see cref="PhoneItem.IsPending"/>). Any order.</summary>
    IAsyncEnumerable<PhoneItem> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Opens the original bytes of an item, starting at <paramref name="fromOffset"/> (0 = the start). The caller disposes the stream.
    /// The implementation decides how to jump: a stream from Android's media store may not be able to seek, so
    /// task 3.8 can open a file descriptor, which can. Throws <see cref="FileNotFoundException"/> when the item is gone.
    /// </summary>
    Task<Stream> OpenReadAsync(string itemId, long fromOffset, CancellationToken cancellationToken);
}
