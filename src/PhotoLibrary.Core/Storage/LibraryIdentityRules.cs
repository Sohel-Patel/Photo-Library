namespace PhotoLibrary.Core.Storage;

/// <summary>What is in a storage folder, as far as "which library is this?" is concerned. Reading it never writes anything.</summary>
/// <param name="Exists">The folder exists.</param>
/// <param name="IsEmpty">The folder has no files and no subfolders (true when it does not exist).</param>
/// <param name="HasDatabase">The folder has <c>data/library.db</c>: a library was used here (made before markers existed, or the marker was lost).</param>
/// <param name="Marker">What reading the marker file found.</param>
public sealed record LibraryFolderFacts(bool Exists, bool IsEmpty, bool HasDatabase, MarkerReadResult Marker)
{
    /// <summary>Reads the facts from the disk. Only reads: no folder or file is made.</summary>
    public static async Task<LibraryFolderFacts> ReadAsync(StorageLayout layout, CancellationToken cancellationToken)
    {
        var marker = await LibraryMarker.ReadAsync(layout, cancellationToken);
        if (!Directory.Exists(layout.Root))
        {
            return new(Exists: false, IsEmpty: true, HasDatabase: false, marker);
        }

        try
        {
            var isEmpty = !Directory.EnumerateFileSystemEntries(layout.Root).Any();
            return new(Exists: true, isEmpty, File.Exists(layout.DatabaseFile), marker);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // The folder cannot be looked into. The marker read says so too (Unreadable), and that is a refusal.
            return new(Exists: true, IsEmpty: false, HasDatabase: false, marker);
        }
    }
}

/// <summary>The one answer of <see cref="LibraryIdentityRules.Decide"/>.</summary>
public enum LibraryIdentityAnswer
{
    /// <summary>The folder's marker and the config name the same library: open it.</summary>
    Ok,

    /// <summary>
    /// The folder has a marker and the config has no id yet (the first start after an update, or a copied folder):
    /// write the folder's id into the config file, then open it.
    /// </summary>
    Adopt,

    /// <summary>
    /// A library from before markers existed (it has <c>data/library.db</c>) and the config has no id: make a marker
    /// with <see cref="LibraryIdentityDecision.LibraryId"/>, write the same id into the config, then open it. Happens once.
    /// </summary>
    UpgradeOldLibrary,

    /// <summary>
    /// No library here yet and the config has no id (today's behaviour): make the folders and a marker with
    /// <see cref="LibraryIdentityDecision.LibraryId"/>, write the same id into the config.
    /// </summary>
    NewLibrary,

    /// <summary>The folder holds a different library than the config names. Do not open it.</summary>
    RefuseOtherLibrary,

    /// <summary>The config names a library, but this folder does not hold it (missing, empty, unplugged disk). Create nothing.</summary>
    RefuseNotFound,

    /// <summary>The marker file is broken or from a newer version. Never make a new id for it. Do not open it.</summary>
    RefuseBrokenMarker,

    /// <summary>The server may not read the folder or its marker. Do not open it.</summary>
    RefuseCannotRead,
}

/// <summary>What the server must do with a storage folder.</summary>
/// <param name="LibraryId">The id the library has (Ok, Adopt) or gets (UpgradeOldLibrary, NewLibrary). Null for a refusal.</param>
/// <param name="Message">One plain-English sentence or two for the log and the "library not found" page.</param>
public sealed record LibraryIdentityDecision(LibraryIdentityAnswer Answer, string? LibraryId, string Message)
{
    /// <summary>True for every answer that must NOT open the folder (and must not create anything in it).</summary>
    public bool IsRefusal => Answer is LibraryIdentityAnswer.RefuseOtherLibrary or LibraryIdentityAnswer.RefuseNotFound
        or LibraryIdentityAnswer.RefuseBrokenMarker or LibraryIdentityAnswer.RefuseCannotRead;

    /// <summary>True when the config file must get <see cref="LibraryId"/> written into it.</summary>
    public bool WritesConfig => Answer is LibraryIdentityAnswer.Adopt or LibraryIdentityAnswer.UpgradeOldLibrary or LibraryIdentityAnswer.NewLibrary;

    /// <summary>True when a new marker file with <see cref="LibraryId"/> must be made in the folder.</summary>
    public bool MakesMarker => Answer is LibraryIdentityAnswer.UpgradeOldLibrary or LibraryIdentityAnswer.NewLibrary;
}

/// <summary>
/// Decides whether a storage folder is "the right library", "missing" or "a different library" (task 4.2, the table in
/// <c>docs/tasks/4.0-phase-4a-overview.md</c>). Plain rules: it reads nothing and writes nothing itself, so every row of
/// the table is one simple test. Doing what the answer says (make a marker, write the config) is the caller's job.
/// </summary>
public static class LibraryIdentityRules
{
    /// <param name="storageRoot">The folder, only used in the messages.</param>
    /// <param name="folder">What is in the folder (<see cref="LibraryFolderFacts.ReadAsync"/>).</param>
    /// <param name="configuredId">The config's <c>LibraryId</c>; null or empty = none yet.</param>
    /// <param name="newId">Makes the id of a new marker; <see cref="LibraryMarker.NewId"/> unless a test gives its own.</param>
    public static LibraryIdentityDecision Decide(
        string storageRoot, LibraryFolderFacts folder, string? configuredId, Func<string>? newId = null)
    {
        var hasConfiguredId = !string.IsNullOrWhiteSpace(configuredId);
        var marker = folder.Marker;

        switch (marker.State)
        {
            case MarkerState.Broken:
                return Refuse(LibraryIdentityAnswer.RefuseBrokenMarker,
                    $"{marker.Problem} The server does not open the library in '{storageRoot}' and does not make a new id for it. " +
                    "Put back the marker file from a backup copy of the folder, or ask for help.");

            case MarkerState.Unreadable:
                return Refuse(LibraryIdentityAnswer.RefuseCannotRead,
                    $"{marker.Problem} Give the server permission to read the folder '{storageRoot}', then start it again.");

            case MarkerState.Found:
                var folderId = marker.Marker!.LibraryId;
                if (!hasConfiguredId)
                {
                    return new(LibraryIdentityAnswer.Adopt, folderId,
                        $"The folder '{storageRoot}' holds library {folderId}. Its id is written into the config file.");
                }

                return LibraryMarker.SameId(folderId, configuredId!)
                    ? new(LibraryIdentityAnswer.Ok, folderId, $"The folder '{storageRoot}' holds the right library ({folderId}).")
                    : Refuse(LibraryIdentityAnswer.RefuseOtherLibrary,
                        $"This folder holds a different library. The folder '{storageRoot}' holds library {folderId}, " +
                        $"but the config file names library {configuredId}. Nothing was changed. Point StorageRoot at the right " +
                        "folder, or connect the disk that holds it.");
        }

        // No marker file in the folder.
        if (hasConfiguredId)
        {
            var what = !folder.Exists ? "does not exist"
                : folder.IsEmpty ? "is empty"
                : folder.HasDatabase ? "holds a library without a marker, so it is not the library the config names"
                : "does not hold a library";
            return Refuse(LibraryIdentityAnswer.RefuseNotFound,
                $"Library not found. The folder '{storageRoot}' {what}. The disk may not be connected. " +
                $"The server looks for library {configuredId} and creates nothing until it is back. Connect the disk, " +
                "or point StorageRoot at the folder that holds the library.");
        }

        if (folder.HasDatabase)
        {
            var id = (newId ?? LibraryMarker.NewId)();
            return new(LibraryIdentityAnswer.UpgradeOldLibrary, id,
                $"The folder '{storageRoot}' holds a library from before library markers existed. It gets the marker {id}, " +
                "and the same id is written into the config file.");
        }

        // Missing, empty, or a folder with other files and no library: today's behaviour, a new library.
        var newLibraryId = (newId ?? LibraryMarker.NewId)();
        return new(LibraryIdentityAnswer.NewLibrary, newLibraryId,
            $"The folder '{storageRoot}' holds no library yet. A new library {newLibraryId} is made there.");
    }

    private static LibraryIdentityDecision Refuse(LibraryIdentityAnswer answer, string message) => new(answer, null, message);
}
