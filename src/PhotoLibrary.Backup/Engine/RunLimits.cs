namespace PhotoLibrary.Backup.Engine;

/// <summary>Who started a run. The names are written to the record of runs, so never rename one.</summary>
public enum RunStarter
{
    /// <summary>The person tapped "Backup now".</summary>
    ByHand,

    /// <summary>Android's background job (task 5.3).</summary>
    Automatic,
}

/// <summary>How patient one run is (task 5.3b). "Backup now" waits for the server and in a pause; an automatic run ends at once, the next job tries again.</summary>
/// <param name="ServerWait">How long the run waits for a server that does not answer. Zero: it is asked once more, then the run ends.</param>
/// <param name="PauseWait">How long the run stays paused. Zero: it ends at once.</param>
/// <param name="Time">The run stops cleanly after this long, at any byte. Null: no limit.</param>
public sealed record RunLimits(RunStarter StartedBy, TimeSpan ServerWait, TimeSpan PauseWait, TimeSpan? Time = null)
{
    /// <summary>Whether a cancelled run was stopped by the person (or by logging out). Otherwise an automatic run "goes on later".</summary>
    public Func<bool>? StoppedByPerson { get; init; }

    public static RunLimits Automatic(TimeSpan time) => new(RunStarter.Automatic, TimeSpan.Zero, TimeSpan.Zero, time);
}

/// <summary>What the phone itself says about the photos that are not backed up yet. No request was made for it.</summary>
/// <param name="Count">Photos and videos of the choice that are not backed up.</param>
/// <param name="OldestSince">Since when the oldest of them waits, or null.</param>
/// <param name="LastFullBackup">When a run last ended with everything backed up, or null.</param>
public sealed record WaitingWork(int Count, DateTimeOffset? OldestSince, DateTimeOffset? LastFullBackup);
