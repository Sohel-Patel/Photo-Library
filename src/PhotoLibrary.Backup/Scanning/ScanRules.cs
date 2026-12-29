using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Scanning;

/// <summary>What the phone's list says about one item, compared with the row we already have.</summary>
public enum ScanChange
{
    /// <summary>Not in the list yet.</summary>
    New,

    /// <summary>The same as before.</summary>
    Unchanged,

    /// <summary>Only the name, the type text or (outside the choice) the place differs. The bytes are the same, so nothing starts again.</summary>
    Renamed,

    /// <summary>The size, modified date or generation differs: the file is changed and its fingerprint is out of date.</summary>
    Changed,
}

/// <summary>The one rule for "is this the same file as before?" (plain C#, no database).</summary>
public static class ScanRules
{
    /// <param name="inChoice">True when the backup choice takes the item where it is now.</param>
    public static ScanChange Compare(BackupItemInfo? existing, PhoneItem listed, bool inChoice = true)
    {
        if (existing is null)
        {
            return ScanChange.New;
        }

        if (existing.SizeBytes != listed.SizeBytes || existing.ModifiedMs != listed.ModifiedUnixMs)
        {
            return ScanChange.Changed;
        }

        var isBackedUp = existing.State == BackupItemState.Confirmed;
        if (existing.Generation != listed.Generation)
        {
            // Android gives a new generation also when a photo is only MOVED to another folder. Inside the choice the file is read again and
            // the server is asked, as always. Outside the choice nobody would do that, so a backed-up photo that was moved out of the camera
            // folder would look "not backed up" for ever: it keeps its state (same size, same date). Its fingerprint is no longer valid.
            return isBackedUp && !inChoice ? ScanChange.Renamed : ScanChange.Changed;
        }

        // That photo comes back into the choice: now it is read again and the server is asked, like any changed item.
        if (isBackedUp && inChoice && existing.IsOutsideChoice && !existing.HasValidFingerprint)
        {
            return ScanChange.Changed;
        }

        // A new "date taken" alone is like a new name: the bytes are the same, only the label is written down again.
        return existing.FileName != listed.FileName || existing.MimeType != listed.MimeType || existing.TakenMs != listed.TakenUnixMs
            ? ScanChange.Renamed
            : ScanChange.Unchanged;
    }
}
