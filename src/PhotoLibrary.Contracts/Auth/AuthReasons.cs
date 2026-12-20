namespace PhotoLibrary.Contracts.Auth;

/// <summary>
/// The "reason" that goes with some refused answers of login and refresh (a field of the problem answer), so an app can
/// show the right words. A wrong password never has a reason: nobody may learn which names exist.
/// </summary>
public static class AuthReasons
{
    /// <summary>The right password of the admin, but from the phone app: the admin account is for the server only (403).</summary>
    public const string AdminNotOnPhone = "AdminNotOnPhone";

    /// <summary>The account was turned off by the admin (403 at login after a right password; 401 at refresh and on any token).</summary>
    public const string AccountDisabled = "AccountDisabled";

    /// <summary>The name of the field in the problem answer.</summary>
    public const string FieldName = "reason";
}
