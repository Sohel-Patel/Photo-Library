using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Scanning;

/// <summary>
/// Reads the phone's photo list and puts it into the backup list (<see cref="BackupStore.ApplyScanAsync"/>): new items, changed
/// items (fingerprint out of date), items that are gone, and pending items that are skipped.
/// </summary>
public static class PhoneScanner
{
    public static async Task<ScanResult> ScanAsync(IPhoneMedia media, BackupStore store, CancellationToken cancellationToken)
    {
        // The whole list is read BEFORE anything is written. If the reading stops half way (Stop, an error), nothing is
        // changed: an item that was not reached is never mistaken for "gone".
        var listed = new List<PhoneItem>();
        await foreach (var item in media.ListAsync(cancellationToken).WithCancellation(cancellationToken))
        {
            listed.Add(item);
        }

        return await store.ApplyScanAsync(listed, cancellationToken);
    }
}
