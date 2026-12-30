using System.Globalization;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Fingerprints;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.Backup.Engine;

/// <summary>Thrown inside a run to end it at once with a result (the server is off, the login ended, a pause ran out...). Never leaves the engine.</summary>
internal sealed class RunEndedException(BackupRunResult result) : Exception(result.Message)
{
    public BackupRunResult Result { get; } = result;
}

/// <summary>Everything one run knows and counts. One object per <c>RunAsync</c>; fields (not properties) where several threads add to them.</summary>
internal sealed class RunState
{
    public RunState(BackupTarget target, BackupChoice choice, RunLimits limits, ProgressReporter progress)
    {
        Target = target;
        Choice = choice;
        Limits = limits;
        Progress = progress;
    }

    public BackupTarget Target { get; }

    /// <summary>What the person wants backed up. Read once, at the start: every scan of this run uses the same choice.</summary>
    public BackupChoice Choice { get; }

    public RunLimits Limits { get; }

    public ProgressReporter Progress { get; }

    public long RunId { get; set; }

    /// <summary>The newest <c>server/status</c>.</summary>
    public ServerStatusResponse Status { get; set; } = null!;

    public HashSet<string> AcceptedTypes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The newest scan of the phone in this run.</summary>
    public ScanResult Scan { get; set; } = null!;

    /// <summary>Items the phone says are still being written: left alone in this run.</summary>
    public IReadOnlySet<string> PendingIds => Scan.PendingItemIds;

    public Fingerprinter Fingerprinter { get; set; } = null!;

    /// <summary>How many items this run works on in all (every batch): the "of N" in "Sending 5 of 669".</summary>
    public int WorkTotal { get; set; }

    /// <summary>How many items the batches before the current one hold: they are counted as done in "Sending 5 of 669".</summary>
    public int WorkBefore { get; set; }

    /// <summary>The room the server has for this user now: the status minus what was sent since. May go below 0 (bytes in a cut piece count too).</summary>
    public long RoomLeft;

    public int FilesSinceStatus;

    public long BytesSinceStatus;

    /// <summary>Set when no more uploads are accepted (the server's words). The run goes on to fingerprint and check, but sends nothing more.</summary>
    public string? UploadsClosedReason { get; set; }

    /// <summary>Set when a file was left out because it does not fit in the room that is left.</summary>
    public bool RoomSkipped { get; set; }

    public string? RoomReason { get; set; }

    public int Confirmed;

    public int Uploaded;

    public long BytesSent;

    /// <summary>Calls in a row that failed while the server still answers <c>server/info</c>. A call that works sets it back to 0.</summary>
    public int ServerFailuresInARow { get; set; }

    /// <summary>The different items in a row that the phone would not give to read. A file that reads fine empties it.</summary>
    public HashSet<string> UnreadableStreak { get; } = new(StringComparer.Ordinal);

    /// <summary>Of those, the ones that got a try for it (when the run ends because the phone stopped giving files, these are put back to "ready", with no tries, as if the run had not touched them).</summary>
    public HashSet<string> UnreadableTriedItems { get; } = new(StringComparer.Ordinal);
}

/// <summary>Plain words for sizes in the sentences the engine writes.</summary>
internal static class ByteText
{
    public static string Format(long bytes)
    {
        if (bytes < 0)
        {
            bytes = 0;
        }

        return bytes switch
        {
            >= 1L << 30 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):0.#} GB"),
            >= 1L << 20 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 20):0.#} MB"),
            >= 1L << 10 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 10):0.#} KB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{bytes} bytes"),
        };
    }
}
