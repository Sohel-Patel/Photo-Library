namespace PhotoLibrary.Server.Auth;

/// <summary>
/// The names of the values inside an access token. Short names keep the token small.
/// "sub", "name" and "role" are standard JWT names; "did" is ours.
/// </summary>
public static class AuthClaims
{
    public const string UserId = "sub";
    public const string UserName = "name";
    public const string Role = "role";
    public const string DeviceId = "did";

    /// <summary>Who makes the tokens and who they are for. Both are this server.</summary>
    public const string Issuer = "PhotoLibrary";
    public const string Audience = "PhotoLibrary";
}
