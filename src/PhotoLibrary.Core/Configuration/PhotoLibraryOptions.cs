namespace PhotoLibrary.Core.Configuration;

/// <summary>
/// The main server settings. They come from config (appsettings.json, the OS config file,
/// PHOTOLIBRARY_ environment variables, command line). Nothing here has a hard-coded default:
/// defaults live in appsettings.json.
/// </summary>
public sealed class PhotoLibraryOptions
{
    /// <summary>Prefix for environment variables, e.g. PHOTOLIBRARY_StorageRoot (used by Docker).</summary>
    public const string EnvironmentPrefix = "PHOTOLIBRARY_";

    /// <summary>Absolute path of the folder that holds photos, thumbnails, database and logs.</summary>
    public string StorageRoot { get; set; } = "";

    /// <summary>HTTP port the server listens on.</summary>
    public int Port { get; set; }

    /// <summary>Total storage limit in GB. Null means no limit.</summary>
    public int? MaxStorageGb { get; set; }

    /// <summary>Uploads stop when free disk space drops below this many GB.</summary>
    public int MinFreeSpaceGb { get; set; }

    /// <summary>Most hashes a client may send in one <c>assets/check</c> request.</summary>
    public int MaxHashesPerCheck { get; set; }
}
