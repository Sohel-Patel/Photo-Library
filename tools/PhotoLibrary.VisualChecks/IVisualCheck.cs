namespace PhotoLibrary.VisualChecks;

/// <summary>One visual check, usually for one task (for example "2.1d"). Add new checks to the list in Program.cs.</summary>
public interface IVisualCheck
{
    /// <summary>The name used with --check, for example "2.1d".</summary>
    string Name { get; }

    /// <summary>One line that says what is checked.</summary>
    string Description { get; }

    Task RunAsync(CheckRun run, DevApi api, CancellationToken cancellationToken);
}
