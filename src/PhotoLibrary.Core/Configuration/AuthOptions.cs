namespace PhotoLibrary.Core.Configuration;

/// <summary>
/// Login and token settings, from the "Auth" section of the config.
/// Defaults live in appsettings.json, not here.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>How long an access token works. Short, because it cannot be revoked.</summary>
    public int AccessTokenMinutes { get; set; }

    /// <summary>How long a refresh token works if it is not used. Every refresh starts this time again.</summary>
    public int RefreshTokenDays { get; set; }

    /// <summary>Wrong passwords in a row before the account is locked.</summary>
    public int MaxFailedLogins { get; set; }

    /// <summary>How long a locked account stays locked.</summary>
    public int LockoutMinutes { get; set; }

    /// <summary>The only password rule: a minimum length.</summary>
    public int MinPasswordLength { get; set; }
}
