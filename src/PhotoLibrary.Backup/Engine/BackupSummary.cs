using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Engine;

/// <summary>
/// The numbers for the Backup screen. Only items still on the phone count (the history rows of items deleted from the phone do not), and
/// only items inside the backup choice, except in <paramref name="BackedUp"/> and in the numbers about what is outside (task 5.2).
/// Everything is read from the phone's own list: no request to the server.
/// </summary>
/// <param name="BackedUp">How many different photos and videos of the phone the server has (confirmed), counted once per fingerprint: copies and
/// duplicates on the phone count once (T20).</param>
/// <param name="Waiting">Not backed up yet: new, fingerprinted, or half sent.</param>
/// <param name="NotAcceptedType">Not sent: the server does not take this type of file.</param>
/// <param name="NotAcceptedRefused">Not sent: the server refused them three times. A new chance comes after 24 hours or with "Try again".</param>
/// <param name="TooBig">Larger than the server's biggest file.</param>
/// <param name="DeletedOnServer">Deleted forever on the server on purpose, so they are not sent again.</param>
/// <param name="SkippedStillWriting">Skipped in the last scan: the phone says they are still being recorded or written.</param>
/// <param name="LastRun">The newest run in the record, or null before the first one. While a run goes on this is that run (not ended yet).</param>
/// <param name="WaitingBytes">About how many bytes the waiting items still have to send (task 3.8: "About 3.2 GB to send").</param>
/// <param name="LastRunInterrupted">True when the newest run never ended and no run is going on now: the app was closed or killed during
/// it (by the person, Android or the phone maker's battery manager). Task 3.8 shows "The backup ... was stopped before it ended".</param>
/// <param name="OutsideChoiceCount">Items on the phone that the backup choice does not take (also those the server already has).</param>
/// <param name="NothingInChoice">The choice takes nothing, but the phone has other photos or videos: "Camera only" found no camera photos.
/// The screen must warn and never say "Backup complete". False for a phone with no photos at all.</param>
public sealed record BackupSummary(
    int BackedUp,
    int Waiting,
    int NotAcceptedType,
    int NotAcceptedRefused,
    int TooBig,
    int DeletedOnServer,
    int SkippedStillWriting,
    BackupRunInfo? LastRun,
    long WaitingBytes = 0,
    bool LastRunInterrupted = false,
    int OutsideChoiceCount = 0,
    bool NothingInChoice = false)
{
    /// <summary>What the choice leaves out and the server does not have: album names and counts, the biggest first ("WhatsApp Images", 1,203).</summary>
    public IReadOnlyList<AlbumCount> NotBackedUpAlbums { get; init; } = [];

    /// <summary>The newest backup ran with another choice than the one the numbers are about: its sentence is not shown (task 5.2d).</summary>
    public bool LastRunWasBeforeChoice { get; init; }

    /// <summary>When a run to this server and account last ended with everything backed up, or null (task 5.3e).</summary>
    public DateTimeOffset? LastFullBackup { get; init; }

    /// <summary>"Backup now" was tapped at least once here: only then does the automatic backup start (question A5).</summary>
    public bool RanByHand { get; init; }

    public int NotAccepted => NotAcceptedType + NotAcceptedRefused;

    /// <summary>The name a run gets in the record when the app was closed during it (written by <c>BackupStore.BeginRunAsync</c>).</summary>
    public const string InterruptedResult = "Interrupted";
}
