namespace PhotoLibrary.Backup.Engine;

/// <summary>What the engine is doing right now.</summary>
public enum BackupStage
{
    /// <summary>Reading the phone's list of photos and videos.</summary>
    Scanning,

    /// <summary>Making the fingerprint of a file (reading it once).</summary>
    Fingerprinting,

    /// <summary>Asking the server which fingerprints it has.</summary>
    Checking,

    /// <summary>Sending a file.</summary>
    Uploading,

    /// <summary>The server does not answer; asking again every 30 seconds (for at most 30 minutes).</summary>
    WaitingForServer,

    /// <summary>The backup is paused (<see cref="BackupPause"/>); nothing is sent.</summary>
    Paused,

    /// <summary>Asking the server whether it kept a file that was just sent.</summary>
    Confirming,
}

/// <summary>
/// A picture of the run for the screen and the notification. The engine sends at most 4 of these a second, so nothing is redrawn all the time.
/// </summary>
/// <param name="ItemNumber">The item being worked on, counting from 1, among <paramref name="ItemCount"/> of the current step: the files of the batch to fingerprint, the batches to check, the files of the batch to send.</param>
/// <param name="FileName">The file being fingerprinted or sent. Null when the stage has no file.</param>
/// <param name="BytesDone">Bytes of that file read or sent so far.</param>
/// <param name="BytesTotal">The size of that file.</param>
/// <param name="RunBytesSent">Bytes sent in the whole run so far.</param>
/// <param name="BytesPerSecond">The speed of sending over the last few seconds (0 when nothing is sent).</param>
/// <param name="Reason">Why the backup is paused (stage <see cref="BackupStage.Paused"/>); null otherwise.</param>
public sealed record BackupProgress(
    BackupStage Stage,
    int ItemNumber,
    int ItemCount,
    string? FileName,
    long BytesDone,
    long BytesTotal,
    long RunBytesSent,
    double BytesPerSecond,
    string? Reason);
