namespace PhotoLibrary.UI.Connect;

/// <summary>
/// "The login ended while the app is open": the server refused the refresh token, or the person logged out. Where must the
/// app go then? Plain rule, tested without a phone.
/// </summary>
public static class LoginWatch
{
    /// <summary>
    /// True when the person must be sent to the Login page: nobody is logged in and the page on the screen is not one that
    /// is meant for people who are not logged in. On the Login page (or Connect) the person stays: moving them there again
    /// would throw away what they are typing.
    /// </summary>
    /// <param name="relativePath">The page's address below the app's address, for example <c>""</c>, <c>trash</c>, <c>login</c>.
    /// A <c>?query</c> or <c>#viewer</c> part is ignored.</param>
    /// <param name="loggedIn">Whether a login is still saved.</param>
    public static bool ShouldGoToLogin(string relativePath, bool loggedIn)
    {
        if (loggedIn)
        {
            return false;
        }

        var end = relativePath.IndexOfAny(['?', '#']);
        var path = (end < 0 ? relativePath : relativePath[..end]).Trim('/');
        return !path.Equals("login", StringComparison.OrdinalIgnoreCase)
            && !path.Equals("connect", StringComparison.OrdinalIgnoreCase)
            && !path.Equals("create-account", StringComparison.OrdinalIgnoreCase) // task 4.6g: a new person is not logged in yet
            && !path.Equals("forgot-password", StringComparison.OrdinalIgnoreCase); // task 4.10: "ask the admin", reached from Login
    }
}
