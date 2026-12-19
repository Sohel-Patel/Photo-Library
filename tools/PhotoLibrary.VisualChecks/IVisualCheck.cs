namespace PhotoLibrary.VisualChecks;

/// <summary>One visual check, usually for one task (for example "2.1d"). Add new checks to the list in CheckList.cs.</summary>
public interface IVisualCheck
{
    /// <summary>The name used with --check, for example "2.1d".</summary>
    string Name { get; }

    /// <summary>One line that says what is checked.</summary>
    string Description { get; }

    /// <summary>
    /// True (the usual case): the check needs the dev login (PL_DEV_USER and PL_DEV_PASSWORD) and gets a logged-in
    /// <see cref="DevApi"/>. False for a check against an empty server, where no account exists yet.
    /// </summary>
    bool NeedsLogin => true;

    /// <summary>
    /// True only for a check that another check starts as a second process (check 4.1 starts 4.1-service as Administrator). It does not
    /// take the one-check-at-a-time lock (its parent holds it) and refuses to run when no check holds the lock.
    /// </summary>
    bool RunsInsideAnotherCheck => false;

    /// <param name="api">Logged in; null when <see cref="NeedsLogin"/> is false.</param>
    Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken);
}
