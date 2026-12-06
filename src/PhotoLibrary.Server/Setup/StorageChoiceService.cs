using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Setup;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Configuration;

namespace PhotoLibrary.Server.Setup;

/// <summary>What happened when the wizard asked to use a folder.</summary>
public enum StorageChoiceOutcome
{
    /// <summary>Folders made, config written: the server restarts in normal mode.</summary>
    Chosen,

    /// <summary>The folder cannot be used (see the message).</summary>
    Invalid,

    /// <summary>The folder has warnings and the person did not confirm them.</summary>
    NeedsConfirmation,

    /// <summary>StorageRoot is set by an environment variable or the command line: the config file cannot change it.</summary>
    SetElsewhere,

    /// <summary>The config file cannot be written.</summary>
    ConfigNotWritable,

    /// <summary>A folder was already chosen; the server is restarting.</summary>
    AlreadyChosen,
}

public sealed record StorageChoiceResult(StorageChoiceOutcome Outcome, StorageFolderReport? Report, string Message);

/// <summary>
/// The storage step of the setup wizard: lists the drives, checks a folder (read only) and, when the person
/// chooses one, makes the storage folders and writes <c>StorageRoot</c> into the config file.
/// </summary>
public sealed class StorageChoiceService(
    DriveSource drives,
    IOptions<PhotoLibraryOptions> options,
    ConfigFileInfo configFile,
    IConfiguration configuration,
    ServerRestart restart,
    ILogger<StorageChoiceService> logger)
{
    private const long BytesPerGb = 1024L * 1024 * 1024;

    // One choice at a time: two browsers that press "Use this folder" together must not both write the config.
    private readonly SemaphoreSlim _lock = new(1, 1);

    public IReadOnlyList<StorageDriveOption> ListDrives() =>
        StorageDrives.List(drives.ReadDrives(), drives.SystemDriveRoot);

    /// <summary>Checks a folder. Writes nothing.</summary>
    public StorageFolderReport Check(string path) =>
        StorageFolderCheck.Check(path, drives.ReadDrives(), drives.SystemDriveRoot, options.Value.MinFreeSpaceGb * BytesPerGb);

    public async Task<StorageChoiceResult> ChooseAsync(ChooseStorageRequest request, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (restart.Requested)
            {
                return new(StorageChoiceOutcome.AlreadyChosen, null, "A storage folder was already chosen. The server is restarting.");
            }

            // Check again: the web app's earlier check may be old, and nobody may skip it.
            var report = Check(request.Path);
            if (!report.CanUse)
            {
                var errors = report.Issues.Where(issue => issue.Severity == IssueSeverity.Error).Select(issue => issue.Message);
                return new(StorageChoiceOutcome.Invalid, report, string.Join(" ", errors));
            }

            if (report.NeedsConfirmation && !request.ConfirmWarnings)
            {
                return new(StorageChoiceOutcome.NeedsConfirmation, report, "Read the warnings and tick \"Use this folder anyway\" first.");
            }

            if (!configFile.Decides(configuration, ConfigFileWriter.StorageRootKey, out var setBy))
            {
                return new(StorageChoiceOutcome.SetElsewhere, report,
                    $"StorageRoot is set by {setBy}, so the wizard cannot change it. Set the folder there and restart the server.");
            }

            // Make the folders and test that the server can write there, before the config points to it.
            try
            {
                await StorageInitializer.EnsureCreatedAsync(new StorageLayout(report.Path), cancellationToken);
            }
            catch (StorageInitializationException ex)
            {
                return new(StorageChoiceOutcome.Invalid, report, $"The server cannot use this folder. {ex.Message}");
            }

            try
            {
                await ConfigFileWriter.SetStorageRootAsync(configFile.Path, report.Path, cancellationToken);
            }
            catch (ConfigFileException ex)
            {
                logger.LogError(ex, "The setup wizard could not write the config file {ConfigFile}", configFile.Path);
                return new(StorageChoiceOutcome.ConfigNotWritable, report, ex.Message);
            }

            restart.TryMark();
            logger.LogInformation(
                "Storage folder chosen in the setup wizard: {StorageRoot}. Written to {ConfigFile}. The server restarts in normal mode.",
                report.Path, configFile.Path);
            return new(StorageChoiceOutcome.Chosen, report, "");
        }
        finally
        {
            _lock.Release();
        }
    }
}
