namespace PhotoLibrary.UI.Connect;

/// <summary>
/// What a tap on the backup notification does inside the app (task 3.8d). It opens the Backup tab, but only when the person is logged in
/// and is on a screen of the tabs: the Connect and Login screens stay as they are (nothing private is shown before the login).
/// </summary>
public static class NotificationRules
{
    /// <summary>The page the notification opens.</summary>
    public const string BackupPage = "backup";

    /// <summary>The value the notification puts in its intent (read again by the activity).</summary>
    public const string OpenBackupValue = "backup";

    /// <param name="relativePath">The page now, below the app's address. A <c>?query</c> or <c>#viewer</c> part is ignored.</param>
    /// <param name="loggedIn">Whether a login is saved.</param>
    /// <returns>True when the app should go to the Backup tab now.</returns>
    public static bool ShouldOpenBackup(string relativePath, bool loggedIn)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        if (!loggedIn)
        {
            return false;
        }

        var end = relativePath.IndexOfAny(['?', '#']);
        var path = (end < 0 ? relativePath : relativePath[..end]).Trim('/');
        return !path.Equals("login", StringComparison.OrdinalIgnoreCase)
            && !path.Equals("connect", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("pair", StringComparison.OrdinalIgnoreCase)
            && !path.Equals(BackupPage, StringComparison.OrdinalIgnoreCase);
    }
}
