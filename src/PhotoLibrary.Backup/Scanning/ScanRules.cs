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

    /// <summary>Only the name or the type text differs. The bytes are the same, so nothing starts again.</summary>
    Renamed,

    /// <summary>The size, modified date or generation differs: the file is changed and its fingerprint is out of date.</summary>
    Changed,
}

/// <summary>The one rule for "is this the same file as before?" (plain C#, no database).</summary>
public static class ScanRules
{
    public static ScanChange Compare(BackupItemInfo? existing, PhoneItem listed)
    {
        if (existing is null)
        {
            return ScanChange.New;
        }

        if (existing.SizeBytes != listed.SizeBytes
            || existing.ModifiedMs != listed.ModifiedUnixMs
            || existing.Generation != listed.Generation)
        {
            return ScanChange.Changed;
        }

        // A new "date taken" alone is like a new name: the bytes are the same, only the label is written down again.
        return existing.FileName != listed.FileName || existing.MimeType != listed.MimeType || existing.TakenMs != listed.TakenUnixMs
            ? ScanChange.Renamed
            : ScanChange.Unchanged;
    }
}
