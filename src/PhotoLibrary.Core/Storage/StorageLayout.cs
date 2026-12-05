using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Core.Storage;

/// <summary>
/// The folder structure inside the storage root. This is the only place that builds these paths,
/// so the rest of the code never joins folder names by hand.
/// <code>
/// StorageRoot/
///   library/        originals, never changed
///   thumbs/         rebuilt automatically, safe to delete
///   uploads/tmp/    resumable uploads in progress
///   data/           library.db (SQLite), jwt-signing.key
///   backups/db/     database backups
///   logs/
/// </code>
/// </summary>
public sealed class StorageLayout
{
    public StorageLayout(string storageRoot)
    {
        if (string.IsNullOrWhiteSpace(storageRoot) || !Path.IsPathFullyQualified(storageRoot))
        {
            throw new ArgumentException($"Storage root must be an absolute path, but it is '{storageRoot}'.", nameof(storageRoot));
        }

        Root = Path.GetFullPath(storageRoot);
        Library = Path.Combine(Root, "library");
        Thumbs = Path.Combine(Root, "thumbs");
        UploadsTmp = Path.Combine(Root, "uploads", "tmp");
        Data = Path.Combine(Root, "data");
        DatabaseFile = Path.Combine(Data, "library.db");
        SigningKeyFile = Path.Combine(Data, "jwt-signing.key");
        BackupsDb = Path.Combine(Root, "backups", "db");
        Logs = Path.Combine(Root, "logs");
    }

    public static StorageLayout FromOptions(PhotoLibraryOptions options) => new(options.StorageRoot);

    public string Root { get; }
    public string Library { get; }
    public string Thumbs { get; }
    public string UploadsTmp { get; }
    public string Data { get; }
    public string DatabaseFile { get; }

    /// <summary>The secret key that signs login tokens. Made on the first run.</summary>
    public string SigningKeyFile { get; }
    public string BackupsDb { get; }
    public string Logs { get; }

    /// <summary>Every folder that must exist before the server starts.</summary>
    public IReadOnlyList<string> RequiredFolders => [Library, Thumbs, UploadsTmp, Data, BackupsDb, Logs];
}
