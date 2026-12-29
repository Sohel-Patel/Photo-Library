using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Scanning;

/// <summary>
/// Reads the phone's photo list and puts it into the backup list (<see cref="BackupStore.ApplyScanAsync"/>): new items, changed
/// items (fingerprint out of date), items that are gone, and pending items that are skipped. The WHOLE list is always handed over; which
/// items the choice takes is only a mark on the rows, so an item outside the choice is never mistaken for "gone" (task 5.2c).
/// </summary>
public static class PhoneScanner
{
    public static async Task<ScanResult> ScanAsync(IPhoneMedia media, BackupStore store, BackupChoice choice, CancellationToken cancellationToken)
    {
        // The whole list is read BEFORE anything is written. If the reading stops half way (Stop, an error), nothing is
        // changed: an item that was not reached is never mistaken for "gone".
        var listed = new List<PhoneItem>();
        await foreach (var item in media.ListAsync(cancellationToken).WithCancellation(cancellationToken))
        {
            listed.Add(item);
        }

        return await store.ApplyScanAsync(listed, choice, cancellationToken);
    }
}
