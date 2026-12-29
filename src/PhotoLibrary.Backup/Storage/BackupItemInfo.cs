namespace PhotoLibrary.Backup.Storage;

/// <summary>One row of the backup list: a phone item and everything the engine knows about its backup.</summary>
public sealed record BackupItemInfo(
    string ItemId,
    string FileName,
    string MimeType,
    long SizeBytes,
    long ModifiedMs,
    long? Generation,
    string? Sha256,
    long? HashedSizeBytes,
    long? HashedModifiedMs,
    long? HashedGeneration,
    BackupItemState State,
    NotAcceptedReason? NotAcceptedReason,
    DateTimeOffset? NotAcceptedAtUtc,
    string? UploadPath,
    DateTimeOffset? UploadStartedUtc,
    long LastOffset,
    int Tries,
    string? LastProblem,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset? ConfirmedUtc,
    bool SentByThisPhone,
    DateTimeOffset? GoneFromPhoneUtc,
    long? TakenMs = null,
    string? Folder = null,
    DateTimeOffset? OutsideChoiceUtc = null)
{
    /// <summary>The date sent with the upload: the phone's "date taken" when it knows one, else the modified date (task 3.8).</summary>
    public long UploadDateMs => TakenMs ?? ModifiedMs;

    /// <summary>
    /// True when the saved fingerprint was computed for the file as it is now (same size, modified date and
    /// generation). Then the file does not have to be read again.
    /// </summary>
    public bool HasValidFingerprint =>
        Sha256 is not null
        && HashedSizeBytes == SizeBytes
        && HashedModifiedMs == ModifiedMs
        && HashedGeneration == Generation;

    /// <summary>True when the item is no longer on the phone (the row stays as history).</summary>
    public bool IsGone => GoneFromPhoneUtc is not null;

    /// <summary>
    /// True when the item is on the phone but the person's choice does not take it (task 5.2: a WhatsApp picture with "Camera only"). It is not
    /// uploaded and not "waiting"; its state and fingerprint stay. <see cref="Folder"/> is where it is (<see cref="Phone.PhoneFolders"/>).
    /// </summary>
    public bool IsOutsideChoice => OutsideChoiceUtc is not null;
}
