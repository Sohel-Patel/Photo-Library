using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Engine;

/// <summary>
/// The numbers for the Backup screen. Only items still on the phone count (the history rows of items deleted from the phone do not).
/// Everything is read from the phone's own list: no request to the server.
/// </summary>
/// <param name="BackedUp">The server has them (confirmed).</param>
/// <param name="Waiting">Not backed up yet: new, fingerprinted, or half sent.</param>
/// <param name="NotAcceptedType">Not sent: the server does not take this type of file.</param>
/// <param name="NotAcceptedRefused">Not sent: the server refused them three times. A new chance comes after 24 hours or with "Try again".</param>
/// <param name="TooBig">Larger than the server's biggest file.</param>
/// <param name="DeletedOnServer">Deleted forever on the server on purpose, so they are not sent again.</param>
/// <param name="SkippedStillWriting">Skipped in the last scan: the phone says they are still being recorded or written.</param>
/// <param name="LastRun">The last run that ended, or null before the first one.</param>
public sealed record BackupSummary(
    int BackedUp,
    int Waiting,
    int NotAcceptedType,
    int NotAcceptedRefused,
    int TooBig,
    int DeletedOnServer,
    int SkippedStillWriting,
    BackupRunInfo? LastRun)
{
    public int NotAccepted => NotAcceptedType + NotAcceptedRefused;
}
