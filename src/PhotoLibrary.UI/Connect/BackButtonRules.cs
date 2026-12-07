namespace PhotoLibrary.UI.Connect;

/// <summary>What the phone's Back button must do.</summary>
public enum BackAction
{
    /// <summary>
    /// Not ours. The system and MAUI go on as they always do: with the viewer open, MAUI goes one step back in the page's history
    /// (the viewer adds <c>#viewer</c> to the address, so that step closes it); on the Photos page, Login and the first Connect
    /// screen there is nothing to go back to, so Android leaves the app (it goes to the background).
    /// </summary>
    LeaveToSystem,

    /// <summary>A question ("Move to trash?", "Delete forever?", "Connect to a different server?") is open: Back means Cancel.</summary>
    CancelQuestion,

    /// <summary>The Trash and Settings tabs: Back goes to the Photos tab.</summary>
    GoToPhotos,

    /// <summary>The Connect page was opened from Settings ("Change server"): Back returns to Settings.</summary>
    GoToSettings,

    /// <summary>The Connect page was opened from the Login page ("Change server"): Back returns to Login.</summary>
    GoToLogin,
}

/// <summary>What the Back button needs to know about the screen.</summary>
/// <param name="RelativePath">The page's address below the app's address (<c>""</c> = Photos, <c>trash</c>, <c>settings</c>, <c>connect</c>,
/// <c>login</c>). A <c>?query</c> or <c>#viewer</c> part is ignored.</param>
/// <param name="QuestionOpen">A question dialog is on the screen.</param>
/// <param name="ConnectOpenedFrom">Where the Connect page was opened from by "Change server": <c>settings</c> or <c>login</c>; null when it was not (first start, a different server found).</param>
public sealed record BackSituation(string RelativePath, bool QuestionOpen, string? ConnectOpenedFrom);

/// <summary>
/// The rules of the Android Back button that are OURS (task 3.3c). Plain C#, tested without a phone.
/// <list type="table">
/// <item><term>A question is open</term><description>Cancel it (also inside the viewer: the question comes first)</description></item>
/// <item><term>Trash, Settings</term><description>go to Photos</description></item>
/// <item><term>Connect, opened from Settings (or from Login)</term><description>go back to Settings (or Login)</description></item>
/// <item><term>anything else</term><description>left to MAUI and Android (viewer: close it; Photos, Login, first Connect: leave the app)</description></item>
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

        return NormalPath(situation.RelativePath) switch
        {
            "trash" or "settings" => BackAction.GoToPhotos,
            "connect" when situation.ConnectOpenedFrom == "settings" => BackAction.GoToSettings,
            "connect" when situation.ConnectOpenedFrom == "login" => BackAction.GoToLogin,
            _ => BackAction.LeaveToSystem,
        };
    }

    /// <summary>The page's address without <c>?...</c>, <c>#...</c> and slashes at the ends, in small letters.</summary>
    public static string NormalPath(string relativePath)
    {
        var end = relativePath.IndexOfAny(['?', '#']);
        return (end < 0 ? relativePath : relativePath[..end]).Trim('/').ToLowerInvariant();
    }
}
