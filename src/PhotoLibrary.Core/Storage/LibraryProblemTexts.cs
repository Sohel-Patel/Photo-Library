namespace PhotoLibrary.Core.Storage;

/// <summary>What the "library not found" page says: short codes for the apps and plain words for the person.</summary>
/// <param name="Reason">One of <see cref="LibraryProblemTexts"/>: <c>NotFound</c>, <c>OtherLibrary</c>, <c>BrokenMarker</c>, <c>CannotRead</c>.</param>
/// <param name="Headline">The big line of the page.</param>
/// <param name="Explanation">What happened, in easy English (it names the folder).</param>
/// <param name="Steps">What to do, in order.</param>
public sealed record LibraryProblemText(string Reason, string Headline, string Explanation, IReadOnlyList<string> Steps);

/// <summary>
/// The words of the "library not found" mode (task 4.2b). Plain rules: no disk access, so every sentence is one simple
/// test. The technical text for the log is <see cref="LibraryIdentityDecision.Message"/>; this is the text for the owner.
/// It never shows library ids: they mean nothing to a person.
/// </summary>
public static class LibraryProblemTexts
{
    public const string NotFound = "NotFound";
    public const string OtherLibrary = "OtherLibrary";
    public const string BrokenMarker = "BrokenMarker";
    public const string CannotRead = "CannotRead";

    private const string Safe = "Your photos are safe: the server did not open this folder and did not change or make anything in it.";

    /// <summary>The text for a refusal. Not for an answer that opens the library (<see cref="LibraryIdentityDecision.IsRefusal"/> is false).</summary>
    public static LibraryProblemText Describe(
        LibraryIdentityDecision decision, LibraryFolderFacts folder, string storageRoot, int recheckSeconds)
    {
        var waitStep = $"Then wait. The server looks again every {recheckSeconds} seconds and starts by itself. You do not need to restart it.";

        switch (decision.Answer)
        {
            case LibraryIdentityAnswer.RefuseNotFound:
                var what = !folder.Exists ? "That folder is not there."
                    : folder.IsEmpty ? "That folder is empty."
                    : folder.HasDatabase ? "That folder holds a library, but it is not the library this server uses."
                    : "There is no photo library in that folder.";
                return new(NotFound, "Your photo library was not found",
                    $"The server looks for your photos in the folder {storageRoot}. {what} The disk may not be connected. {Safe}",
                [
                    "Connect the disk that holds your photos and switch it on (for example a USB disk).",
                    waitStep,
                    "If you moved your photos to another folder on purpose, change StorageRoot in the config file to the new folder, then restart the server.",
                ]);

            case LibraryIdentityAnswer.RefuseOtherLibrary:
                return new(OtherLibrary, "This folder holds a different library",
                    $"The server was set up for one photo library, but the folder {storageRoot} holds another one. {Safe}",
                [
                    "Connect the disk that holds the right library.",
                    waitStep,
                    "Or, if the config file points at the wrong folder or names the wrong library, put it right, then restart the server.",
                ]);

            case LibraryIdentityAnswer.RefuseBrokenMarker:
                return new(BrokenMarker, "The library's marker file is damaged",
                    $"The folder {storageRoot} has a small file called photolibrary-library.json. The server cannot read it. " +
                    $"{folder.Marker.Problem} {Safe}",
                [
                    "Put back the file photolibrary-library.json from a backup copy of the folder.",
                    "Do not make a new one: the server would not know your library any more.",
                    waitStep,
                    "If you have no copy, ask the person who set up the server for help.",
                ]);

            case LibraryIdentityAnswer.RefuseCannotRead:
                return new(CannotRead, "The server may not read the library folder",
                    $"The server is not allowed to look into the folder {storageRoot}. {folder.Marker.Problem} {Safe}",
                [
                    "Give the server permission to read and change this folder.",
                    waitStep,
                ]);

            default:
                throw new ArgumentException($"{decision.Answer} opens the library, so it has no \"library not found\" text.", nameof(decision));
        }
    }
}
