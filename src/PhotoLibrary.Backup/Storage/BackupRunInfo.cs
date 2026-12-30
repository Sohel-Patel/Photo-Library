namespace PhotoLibrary.Backup.Storage;

/// <summary>One line of the record of runs: when a backup started and ended, who started it, how it ended, and what it did.</summary>
/// <param name="Result">The name of the result (see <c>BackupRunKind</c>), or "Interrupted" when the app was closed during the run. Null while the run goes on.</param>
/// <param name="Message">The sentence the screen shows for the result.</param>
/// <param name="ItemsConfirmed">How many items became "backed up" in this run (sent now, or the server already had them).</param>
/// <param name="ItemsUploaded">How many of those were really sent by this phone in this run.</param>
public sealed record BackupRunInfo(
    long RunId,
    string ServerId,
    string UserName,
    DateTimeOffset StartedUtc,
    DateTimeOffset? EndedUtc,
    string? Result,
    string? Message,
    int ItemsConfirmed,
    int ItemsUploaded,
    long BytesSent,
    Engine.RunStarter StartedBy = Engine.RunStarter.ByHand);
