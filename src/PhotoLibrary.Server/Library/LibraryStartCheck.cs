using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.WindowsService;
using ILogger = Serilog.ILogger;

namespace PhotoLibrary.Server.Library;

/// <summary>What the check found: the decision and the facts it was based on.</summary>
public sealed record LibraryCheckResult(LibraryIdentityDecision Decision, LibraryFolderFacts Facts);

/// <summary>
/// Task 4.2b: asks "is this folder the right library?" before the server opens it (before any folder is made).
/// <see cref="EvaluateAsync"/> only reads. <see cref="ApplyAsync"/> does what a good answer says (write the marker and the
/// config id), and never runs for a refusal: a refused folder is not changed in any way.
/// Every decision is logged with the start-up logger, because that log works when the library disk is missing.
/// </summary>
public static class LibraryStartCheck
{
    /// <summary>Reads the folder and decides. Writes nothing, makes nothing.</summary>
    public static async Task<LibraryCheckResult> EvaluateAsync(
        string storageRoot, string? configuredId, CancellationToken cancellationToken)
    {
        var facts = await LibraryFolderFacts.ReadAsync(new StorageLayout(storageRoot), cancellationToken);
        return new(LibraryIdentityRules.Decide(storageRoot, facts, configuredId), facts);
    }

    /// <summary>
    /// Evaluates and, for an answer that opens the library, does what it says. Logs the decision. For a refusal nothing is
    /// written. A config file that cannot be written is only a warning: the marker in the folder is the truth, and the next
    /// start adopts it again.
    /// </summary>
    /// <exception cref="StorageInitializationException">A new library's folders or its marker cannot be made.</exception>
    public static async Task<LibraryCheckResult> RunAsync(
        string storageRoot, string? configuredId, string configFile, TimeProvider time, ILogger log, CancellationToken cancellationToken)
    {
        var result = await EvaluateAsync(storageRoot, configuredId, cancellationToken);
        var decision = result.Decision;

        if (decision.IsRefusal)
        {
            LogRefusal(log, decision, firstTime: true);
            return result;
        }

        log.Information("Library check: {Answer}. {Message}", decision.Answer, decision.Message);
        var layout = new StorageLayout(storageRoot);
        var libraryId = decision.LibraryId!;

        if (decision.MakesMarker)
        {
            await StorageInitializer.EnsureCreatedAsync(layout, cancellationToken); // a marker needs the folder
            libraryId = await MakeMarkerAsync(layout, libraryId, time, log, cancellationToken);
        }

        if (decision.WritesConfig)
        {
            try
            {
                await ConfigFileWriter.SetLibraryIdAsync(configFile, libraryId, cancellationToken);
                log.Information("Library id {LibraryId} written into the config file {ConfigFile}", libraryId, configFile);
            }
            catch (ConfigFileException ex)
            {
                log.Warning(ex, "The library id could not be written into the config file {ConfigFile}. The server starts anyway; the marker in the folder is used again at the next start", configFile);
            }
        }

        return result;
    }

    /// <summary>Logs a refusal as a warning, and (for the installed Windows service) as one Event Log line.</summary>
    public static void LogRefusal(ILogger log, LibraryIdentityDecision decision, bool firstTime)
    {
        log.Warning("Library check: {Answer}. {Message} The server opens nothing and creates nothing, and looks again by itself", decision.Answer, decision.Message);
        if (firstTime && WindowsServiceSetup.IsRunningAsService)
        {
            WindowsEventLogWriter.TryWriteLibraryProblem(decision.Message);
        }
    }

    // A marker is made once. If another start made one in the meantime, its id is the one that counts.
    private static async Task<string> MakeMarkerAsync(
        StorageLayout layout, string libraryId, TimeProvider time, ILogger log, CancellationToken cancellationToken)
    {
        try
        {
            var made = await LibraryMarker.CreateAsync(layout, libraryId, time.GetUtcNow().UtcDateTime, cancellationToken);
            log.Information("Library marker made in {StorageRoot}: library {LibraryId}", layout.Root, made.LibraryId);
            return made.LibraryId;
        }
        catch (LibraryMarkerExistsException)
        {
            var again = await LibraryMarker.ReadAsync(layout, cancellationToken);
            return again.State == MarkerState.Found
                ? again.Marker!.LibraryId
                : throw new StorageInitializationException(
                    $"The library marker in '{layout.Root}' cannot be read. {again.Problem}", new IOException(again.Problem));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageInitializationException($"The library marker cannot be written in '{layout.Root}'. {ex.Message}", ex);
        }
    }
}
