namespace PhotoLibrary.Backup.Storage;

/// <summary>Where one phone item is in the backup. The names are written to the database, so never rename one.</summary>
public enum BackupItemState
{
    /// <summary>No valid fingerprint yet (found for the first time, or the file changed).</summary>
    New,

    /// <summary>The fingerprint is known and still belongs to the file as it is now.</summary>
    Hashed,

    /// <summary>An upload is in progress; its address on the server is saved.</summary>
    Uploading,

    /// <summary>The server said (assets/check) that it has the file.</summary>
    Confirmed,

    /// <summary>The server has this fingerprint on its "deleted forever" list: it is not uploaded again.</summary>
    DeletedOnServer,

    /// <summary>Not uploaded: the server does not take this type, or refused it three times. Never permanent (see <see cref="NotAcceptedReason"/>).</summary>
    NotAccepted,

    /// <summary>Larger than the server's biggest file. Never fingerprinted or sent; asked again every run.</summary>
    TooBig,
}

/// <summary>Why an item is <see cref="BackupItemState.NotAccepted"/>.</summary>
public enum NotAcceptedReason
{
    /// <summary>The type is not in the server's list of accepted types. Worked out again every run.</summary>
    Type,

    /// <summary>The server refused the upload three times. Another chance after 24 hours, or at once with "Try again".</summary>
    Refused,
}
