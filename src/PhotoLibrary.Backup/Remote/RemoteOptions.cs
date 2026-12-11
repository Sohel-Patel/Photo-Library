namespace PhotoLibrary.Backup.Remote;

/// <summary>The numbers of the server talk. The defaults are the ones of the plan (section 7); tests use smaller ones.</summary>
public sealed class RemoteOptions
{
    /// <summary>How many bytes one tus PATCH carries (8 MB). Each piece is streamed from the file: it is never held in memory.</summary>
    public int PieceSizeBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>
    /// A request that makes no progress for this long counts as a network failure. For an upload piece "progress" is bytes
    /// handed to the network; the wait for the answer after the last byte of a piece counts against the same limit.
    /// </summary>
    public TimeSpan NoProgressLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The longest wait for the answer to a small call (status, check, forget, tus start / HEAD / DELETE).</summary>
    public TimeSpan CallLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The clock of the limits. Tests give a fake one, so no test waits for real.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}
