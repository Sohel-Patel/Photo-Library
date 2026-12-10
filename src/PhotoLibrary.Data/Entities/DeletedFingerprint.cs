namespace PhotoLibrary.Data.Entities;

/// <summary>
/// The fingerprint (SHA-256) of a photo or video that its owner deleted FOREVER, so the phone does not back
/// it up again. Only three facts are stored: whose it was, its fingerprint and when it went. No file name, size,
/// date taken, location, camera or device (see docs/tasks/3.6-deleted-forever.md, section 7).
/// </summary>
/// <remarks>
/// Written in one place only (<c>TrashPurger</c>, in the same transaction that deletes the row). Removed by
/// "forget", by the startup check when the file is back in the library, and when the user is removed.
/// </remarks>
public class DeletedFingerprint
{
    /// <summary>The user. Part of the key: a family member with the same photo is not affected.</summary>
    public Guid OwnerId { get; set; }

    /// <summary>64 lower-case hex characters, the same form as <c>Asset.Sha256</c>.</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>When the item was deleted forever (UTC).</summary>
    public DateTime DeletedAtUtc { get; set; }
}
