namespace PhotoLibrary.Backup.Remote;

/// <summary>What the server said about a list of fingerprints. A fingerprint in neither set is on the server (or in its trash): backed up.</summary>
/// <param name="Missing">The server does not have these: upload them.</param>
/// <param name="DeletedOnServer">The user deleted these forever on the server: do not upload them.</param>
public sealed record AssetCheckOutcome(IReadOnlySet<string> Missing, IReadOnlySet<string> DeletedOnServer)
{
    public static AssetCheckOutcome Empty { get; } =
        new(new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
}
