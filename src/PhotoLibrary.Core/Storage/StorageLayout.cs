using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Core.Storage;

/// <summary>
/// The folder structure inside the storage root. This is the only place that builds these paths,
/// so the rest of the code never joins folder names by hand.
/// <code>
/// StorageRoot/
///   photolibrary-library.json   the library marker: this folder's library id (task 4.2, LibraryMarker)
///   library/        originals, never changed
///   thumbs/         rebuilt automatically, safe to delete
///     ab/           &lt;assetId&gt;-small.webp, &lt;assetId&gt;-preview.webp (ab = first 2 characters of the id)
///     tmp/          temporary files of the image library while it works on very big photos
///   uploads/tmp/    resumable uploads in progress
///   data/           library.db (SQLite), jwt-signing.key, server-identity.key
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
        MarkerFile = Path.Combine(Root, MarkerFileName);
        Library = Path.Combine(Root, "library");
        Thumbs = Path.Combine(Root, "thumbs");
        ThumbsTmp = Path.Combine(Thumbs, "tmp");
        UploadsTmp = Path.Combine(Root, "uploads", "tmp");
        Data = Path.Combine(Root, "data");
        DatabaseFile = Path.Combine(Data, "library.db");
        SigningKeyFile = Path.Combine(Data, "jwt-signing.key");
        ServerKeyFile = Path.Combine(Data, "server-identity.key");
        BackupsDb = Path.Combine(Root, "backups", "db");
        Logs = Path.Combine(Root, "logs");
    }

    public static StorageLayout FromOptions(PhotoLibraryOptions options) => new(options.StorageRoot);

    /// <summary>The name of the library marker file in the top of the storage root.</summary>
    public const string MarkerFileName = "photolibrary-library.json";

    public string Root { get; }

    /// <summary>The library marker (<see cref="LibraryMarker"/>): which library this folder holds.</summary>
    public string MarkerFile { get; }
    public string Library { get; }
    public string Thumbs { get; }

    /// <summary>
    /// Where the image library (ImageMagick) puts its temporary files when a photo does not fit in
    /// its memory limit. Without this it would use the system temp folder, outside the storage root.
    /// </summary>
    public string ThumbsTmp { get; }
    public string UploadsTmp { get; }
    public string Data { get; }
    public string DatabaseFile { get; }

    /// <summary>The secret key that signs login tokens. Made on the first run.</summary>
    public string SigningKeyFile { get; }

    /// <summary>The key pair with which the server proves to a phone that it is the same server (task 4.9). Made on the first run.</summary>
    public string ServerKeyFile { get; }
    public string BackupsDb { get; }
    public string Logs { get; }

    /// <summary>
    /// Turns a path saved in the database (for example "library/suhel/2026/12/IMG.jpg") into a full path.
    /// Refuses a path that would lead outside the storage root (for example with ".."), so a bad
    /// database value can never make the server read or write somewhere else on the computer.
    /// </summary>
    /// <exception cref="ArgumentException">The path leads outside the storage root.</exception>
    public string ToFullPath(string relativePath)
    {
        var fullPath = Path.GetFullPath(Path.Combine(Root, relativePath));
        var rootWithSeparator = Path.EndsInDirectorySeparator(Root) ? Root : Root + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSeparator, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The path '{relativePath}' is outside the storage root.", nameof(relativePath));
        }

        return fullPath;
    }

    /// <summary>
    /// The opposite of <see cref="ToFullPath"/>: turns a full path inside the storage root into the form
    /// saved in the database, with '/' on every system, for example "library/suhel/2026/12/IMG.jpg".
    /// </summary>
    /// <exception cref="ArgumentException">The path is not inside the storage root.</exception>
    public string ToRelativePath(string fullPath)
    {
        var relativePath = Path.GetRelativePath(Root, Path.GetFullPath(fullPath));

        if (relativePath == "." || relativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException($"The path '{fullPath}' is not inside the storage root.", nameof(fullPath));
        }

        return relativePath.Replace('\\', '/');
    }

    /// <summary>Every folder that must exist before the server starts.</summary>
    public IReadOnlyList<string> RequiredFolders => [Library, Thumbs, ThumbsTmp, UploadsTmp, Data, BackupsDb, Logs];
}
