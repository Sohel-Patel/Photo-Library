using PhotoLibrary.Backup.Fingerprints;
using PhotoLibrary.Backup.Remote;

namespace PhotoLibrary.Backup.Engine;

/// <summary>The numbers of the engine. The defaults are the ones of the plan; tests use smaller ones and a clock they move by hand.</summary>
public sealed class BackupEngineOptions
{
    /// <summary>The numbers of the server talk (piece size, the 60 second limits) and the CLOCK of the whole engine (<see cref="RemoteOptions.Time"/>).</summary>
    public RemoteOptions Remote { get; init; } = new();

    /// <summary>How long the engine waits for a server that does not answer, before the run ends as "server off" (30 minutes).</summary>
    public TimeSpan ServerWaitLimit { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>How often it asks <c>server/info</c> while it waits (30 seconds, the rhythm of the "Server is on / off" chip).</summary>
    public TimeSpan ServerPollInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a pause may last before the run ends cleanly as "paused" (30 minutes). Zero: end at once.</summary>
    public TimeSpan PauseWaitLimit { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// After the last byte of a file was sent: how long the engine keeps asking whether the server saved it, when the server still
    /// has "all bytes" but not the file (it may be saving it). After that one try is counted.
    /// </summary>
    public TimeSpan ConfirmWindow { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often it asks inside <see cref="ConfirmWindow"/>.</summary>
    public TimeSpan ConfirmPollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>An item the server refused three times gets another chance after this long (24 hours).</summary>
    public TimeSpan RefusedRetryAfter { get; init; } = TimeSpan.FromHours(24);

    /// <summary>How many tries an item gets before it is "not accepted" (3).</summary>
    public int MaxTries { get; init; } = 3;

    /// <summary>The shortest time between two progress reports (250 ms = at most 4 a second).</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary><c>server/status</c> is read again after this many files were sent...</summary>
    public int StatusReadEveryFiles { get; init; } = 50;

    /// <summary>...or this many bytes (1 GB).</summary>
    public long StatusReadEveryBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>
    /// How many times in a row a call may fail while the server still answers <c>server/info</c> (a broken connection, a server
    /// that answers 500) before the run ends as "server off". It stops a loop that would never end.
    /// </summary>
    public int MaxServerFailuresInARow { get; init; } = 5;

    /// <summary>
    /// A request for an upload answered 423 (the server still holds the upload for an earlier, cut request): how long to wait before asking again
    /// (3 seconds). Not a try, and the upload is NOT thrown away. Gate 4.3: after the Wi-Fi came back the server still held the old request for
    /// about 40 seconds, and the app started the 85 MB file again from byte 0.
    /// </summary>
    public TimeSpan UploadLockedRetryInterval { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>How long the engine keeps asking while the upload stays locked (5 minutes), before it counts one try.</summary>
    public TimeSpan UploadLockedWaitLimit { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How many DIFFERENT files in a row the phone may refuse to give before the run ends as "media not allowed" (3). The usual cause is
    /// that the photo permission was removed while the run was going; that is not the fault of any one file. One unreadable file is only a try.
    /// </summary>
    public int MaxUnreadableFilesInARow { get; init; } = 3;

    /// <summary>The thread that reads files for fingerprints. When null, every run makes (and ends) its own. Task 3.8 gives one with Android's background priority.</summary>
    public FingerprintThread? FingerprintThread { get; init; }
}
