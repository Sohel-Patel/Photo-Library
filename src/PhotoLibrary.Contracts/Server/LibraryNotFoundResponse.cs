namespace PhotoLibrary.Contracts.Server;

/// <summary>
/// The answer of <c>GET /api/v1/server/info</c> (status 503) while the server is in "library not found" mode: the
/// configured library folder is missing, empty or holds another library, so the server opened nothing. The web page shows
/// the words. The phone app only looks at the 503 and shows "Server is off".
/// </summary>
/// <param name="Reason"><c>NotFound</c>, <c>OtherLibrary</c>, <c>BrokenMarker</c> or <c>CannotRead</c>.</param>
/// <param name="Headline">The big line of the page.</param>
/// <param name="Explanation">What happened, in easy English.</param>
/// <param name="Steps">What to do, in order.</param>
/// <param name="StorageRoot">The folder the server looks at.</param>
/// <param name="RecheckSeconds">How often the server looks again.</param>
public sealed record LibraryNotFoundResponse(
    string Reason, string Headline, string Explanation, IReadOnlyList<string> Steps, string StorageRoot, int RecheckSeconds);
