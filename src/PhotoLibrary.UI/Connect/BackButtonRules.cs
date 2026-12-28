namespace PhotoLibrary.UI.Connect;

/// <summary>What the phone's Back button must do.</summary>
public enum BackAction
{
    /// <summary>
    /// Not ours. The system and MAUI go on as they always do: with the viewer open, MAUI goes one step back in the page's history
    /// (the viewer adds <c>#viewer</c> to the address, so that step closes it).
    /// </summary>
    LeaveToSystem,

    /// <summary>
    /// A root screen (Photos, Login, the first Connect screen) with nothing open on it: Back moves the app to the background, like
    /// Google Photos does. Without this Android finishes the activity and the next start is fresh (page and scroll place lost).
    /// </summary>
    MoveToBackground,

    /// <summary>A question ("Move to trash?", "Delete forever?", "Connect to a different server?") is open: Back means Cancel.</summary>
    CancelQuestion,

    /// <summary>Photos are being selected in the grid: Back ends the selection (task 5.1g).</summary>
    EndSelection,

    /// <summary>The Trash and Settings tabs: Back goes to the Photos tab.</summary>
    GoToPhotos,

    /// <summary>The Connect page was opened from Settings ("Change server"): Back returns to Settings.</summary>
    GoToSettings,

    /// <summary>A page under the Backup tab (Set up backup, the three lists): Back returns to the Backup tab (task 3.8d).</summary>
    GoToBackup,

    /// <summary>"Create your account" (after scanning an invite): Back returns to Connect (task 4.6g).</summary>
    GoToConnect,

    /// <summary>The Connect page was opened from the Login page ("Change server"), or "Forgot password?" is open (task 4.10): Back returns to Login.</summary>
    GoToLogin,
}

/// <summary>What the Back button needs to know about the screen.</summary>
/// <param name="RelativePath">The page's address below the app's address (<c>""</c> = Photos, <c>trash</c>, <c>settings</c>, <c>connect</c>,
/// <c>login</c>), as the browser shows it. The page is told without its <c>?query</c> and <c>#fragment</c>; a <c>#viewer</c> at the end
/// means the photo viewer is open.</param>
/// <param name="QuestionOpen">A question dialog is on the screen.</param>
/// <param name="ConnectOpenedFrom">Where the Connect page was opened from by "Change server": <c>settings</c> or <c>login</c>; null when it was not (first start, a different server found).</param>
/// <param name="ViewerIsOpen">The photo viewer says itself that it is open (it has added its history entry). In the phone app this is the sure way: the page does not always tell the app about the <c>#viewer</c> address change.</param>
/// <param name="SelectionOn">Photos are being selected in the grid (the bar with the count is on the screen).</param>
public sealed record BackSituation(string RelativePath, bool QuestionOpen, string? ConnectOpenedFrom, bool ViewerIsOpen = false, bool SelectionOn = false)
{
    /// <summary>The photo viewer is open: it says so, or the address ends with <c>#viewer</c>.</summary>
    public bool ViewerOpen => ViewerIsOpen || BackButtonRules.HasViewerFragment(RelativePath);
}

/// <summary>
/// The rules of the Android Back button that are OURS (task 3.3c). Plain C#, tested without a phone.
/// <list type="table">
/// <item><term>A question is open</term><description>Cancel it (also inside the viewer: the question comes first)</description></item>
/// <item><term>Trash, Settings, Backup</term><description>go to Photos</description></item>
/// <item><term>Connect, opened from Settings (or from Login)</term><description>go back to Settings (or Login)</description></item>
/// <item><term>Set up backup, the Backup lists (task 3.8d)</term><description>go back to the Backup tab</description></item>
/// <item><term>The viewer is open</term><description>left to MAUI: it goes back in the history, which closes the viewer</description></item>
/// <item><term>Photos are being selected</term><description>end the selection (after a question and the viewer, before the page's own rule)</description></item>
/// <item><term>Photos, Login, first Connect</term><description>move the app to the background (like Google Photos)</description></item>
/// <item><term>anything else</term><description>left to MAUI and Android</description></item>
/// </list>
/// </summary>
public static class BackButtonRules
{
    public static BackAction Decide(BackSituation situation)
    {
        if (situation.QuestionOpen)
        {
            return BackAction.CancelQuestion;
        }

        if (situation.ViewerOpen)
        {
            return BackAction.LeaveToSystem; // MAUI closes the viewer: one step back in the history
        }

        if (situation.SelectionOn)
        {
            return BackAction.EndSelection;
        }

        return NormalPath(situation.RelativePath) switch
        {
            "trash" or "settings" or "backup" => BackAction.GoToPhotos,
            "change-password" => BackAction.GoToSettings, // task 4.6g: opened from Settings
            "create-account" => BackAction.GoToConnect,
            "forgot-password" => BackAction.GoToLogin, // task 4.10: opened from Login
            "backup-setup" => BackAction.GoToBackup, // task 3.8d: the "Set up backup" page is opened from the Backup tab
            var list when list.StartsWith("backup/", StringComparison.Ordinal) => BackAction.GoToBackup, // its three lists
            "connect" when situation.ConnectOpenedFrom == "settings" => BackAction.GoToSettings,
            "connect" when situation.ConnectOpenedFrom == "login" => BackAction.GoToLogin,
            "" or "login" or "connect" => BackAction.MoveToBackground,
            _ => BackAction.LeaveToSystem,
        };
    }

    /// <summary>
    /// The address below the app's base address, WITH its <c>#fragment</c> (the viewer's <c>#viewer</c>). Blazor's own
    /// <c>ToBaseRelativePath</c> cuts the <c>#...</c> off, and then the Back button would never know that the viewer is open.
    /// </summary>
    public static string RelativeAddress(string baseUri, string uri)
    {
        var relative = uri.StartsWith(baseUri, StringComparison.OrdinalIgnoreCase) ? uri[baseUri.Length..] : uri;
        return relative.TrimStart('/');
    }

    /// <summary>The address ends with <c>#viewer</c> (the viewer's own history entry).</summary>
    public static bool HasViewerFragment(string relativePath) =>
        relativePath.EndsWith("#viewer", StringComparison.OrdinalIgnoreCase);

    /// <summary>The page's address without <c>?...</c>, <c>#...</c> and slashes at the ends, in small letters.</summary>
    public static string NormalPath(string relativePath)
    {
        var end = relativePath.IndexOfAny(['?', '#']);
        return (end < 0 ? relativePath : relativePath[..end]).Trim('/').ToLowerInvariant();
    }
}
