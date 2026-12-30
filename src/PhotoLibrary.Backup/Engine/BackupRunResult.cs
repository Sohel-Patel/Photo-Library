using System.Globalization;

namespace PhotoLibrary.Backup.Engine;

/// <summary>How a run ended. The names are written to the record of runs, so never rename one.</summary>
public enum BackupRunKind
{
    /// <summary>Every item still on the phone is backed up, deleted on the server on purpose, not accepted, or too big.</summary>
    Complete,

    /// <summary>The run went through everything, but some items are not backed up yet (a try went wrong, a file is still being read...).</summary>
    NotComplete,

    /// <summary>The person pressed Stop.</summary>
    Stopped,

    /// <summary>The backup stayed paused for longer than the limit. The list is correct; the next run goes on.</summary>
    Paused,

    /// <summary>The server did not answer for 30 minutes.</summary>
    ServerOff,

    /// <summary>The server has no more room (or takes no uploads). The server's own words are in <see cref="BackupRunResult.Reason"/>.</summary>
    ServerFull,

    /// <summary>The login ended and the app could not renew it.</summary>
    LoginEnded,

    /// <summary>The address answers, but it is not the server these photos are backed up to. Nothing was changed or sent.</summary>
    DifferentServer,

    /// <summary>The phone does not give the original files (for example the photo location permission is missing). Nothing was done.</summary>
    MediaNotAllowed,

    /// <summary>A run is going on already.</summary>
    AlreadyRunning,

    /// <summary>The server answered something the app did not expect, so the run stopped.</summary>
    Failed,

    /// <summary>"Camera only" is chosen and the phone has photos or videos, but none in the camera folder (task 5.2). Never called "complete".</summary>
    NothingInChoice,

    /// <summary>A short automatic run ended before everything was sent: its time was over, Android stopped it, or "Backup now" took over
    /// (task 5.3). Nothing is wrong, and it is never called "complete": the next run goes on from the same byte.</summary>
    TimeIsUp,
}

/// <summary>The end of one run: what happened, a plain sentence for the screen, and what was done.</summary>
/// <param name="Message">A plain sentence for the person.</param>
/// <param name="ItemsNotBackedUp">How many items are still waiting to be backed up (only for <see cref="BackupRunKind.NotComplete"/>, <see cref="BackupRunKind.ServerFull"/> and the kinds that ended early).</param>
/// <param name="Reason">The server's own words (<see cref="BackupRunKind.ServerFull"/>) or the reason of the pause (<see cref="BackupRunKind.Paused"/>).</param>
/// <param name="ItemsConfirmed">Items that became "backed up" in this run.</param>
/// <param name="ItemsUploaded">Of those, the files this phone really sent.</param>
/// <param name="BytesSent">Bytes sent in this run (also those of a file that did not finish).</param>
/// <param name="ItemsNotAccepted">Items on the phone that are "Not accepted" at the end (the server refused them three times, or does not take
/// their type). A run that sent everything else is still <see cref="BackupRunKind.Complete"/>, but it does not SAY only "Backup complete"
/// (gate 3.9c: a file the server never got was hidden behind those words).</param>
public sealed record BackupRunResult(
    BackupRunKind Kind,
    string Message,
    int ItemsNotBackedUp = 0,
    string? Reason = null,
    int ItemsConfirmed = 0,
    int ItemsUploaded = 0,
    long BytesSent = 0,
    int ItemsNotAccepted = 0)
{
    public bool IsComplete => Kind == BackupRunKind.Complete;

    /// <summary>The sentence of <see cref="BackupRunKind.NothingInChoice"/>.</summary>
    public const string NoCameraPhotos =
        "No camera photos were found, so nothing was backed up. Camera only takes your phone's camera folder. To back up your other photos and videos, choose \"Everything\".";

    /// <summary>"Backup finished · 1 item could not be backed up" (no full stop: the tab's headline; the run's message adds one).</summary>
    public static string FinishedWithNotAccepted(int count) =>
        string.Create(CultureInfo.InvariantCulture, $"Backup finished · {count} {(count == 1 ? "item" : "items")} could not be backed up");
}
