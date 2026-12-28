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

    /// <summary>
    /// How long a signed thumbnail link (small or preview) works, at least. Long, because the browser can only
    /// reuse a cached thumbnail while its link stays the same. A link works for this time up to twice this time.
    /// </summary>
    public int ThumbnailUrlHours { get; set; }

    /// <summary>How long a signed link to an original works, at least (up to twice this time).</summary>
    public int OriginalUrlHours { get; set; }

    /// <summary>How long a pairing code (the QR code that logs a phone in) works. Short: it is a login without a password.</summary>
    public int PairingCodeMinutes { get; set; }

    /// <summary>
    /// The most tries per minute (from one network address) the pairing endpoint accepts, right or wrong. More get 429.
    /// A second wall behind the unguessable code: that endpoint needs no login.
    /// </summary>
    public int PairAttemptsPerMinute { get; set; }

    /// <summary>
    /// The most login tries per minute (from one network address) the login endpoint accepts, right or wrong. More get 429.
    /// This is a second wall next to the lockout of the account (<see cref="MaxFailedLogins"/>), which stays as it is.
    /// </summary>
    public int LoginAttemptsPerMinute { get; set; }

    /// <summary>
    /// How long an invite for a new family member works (the QR code the admin shows). Longer than a pairing code,
    /// because the person may need to install the app first.
    /// </summary>
    public int InviteMinutes { get; set; }

    /// <summary>
    /// The most tries per minute (from one network address) the two invite endpoints accept together
    /// (<c>invites/peek</c> and <c>invites/accept</c>), right or wrong. More get 429. Neither needs a login.
    /// </summary>
    public int InviteAttemptsPerMinute { get; set; }

    /// <summary>
    /// The most questions per minute (from one network address) that <c>server/prove</c> answers. More get 429. That endpoint needs
    /// no login, and every answer costs the server a signature.
    /// </summary>
    public int ProofAttemptsPerMinute { get; set; }

    /// <summary>
    /// The most tries per minute (from one network address) that <c>auth/recover</c> (the admin's recovery code, task 4.10) accepts,
    /// right or wrong. More get 429. A second wall next to the recovery's own lockout of the account.
    /// </summary>
    public int RecoveryAttemptsPerMinute { get; set; }

    /// <summary>
    /// How old an account's entry in the in-memory account gate may get before it is read from the database again (task 4.10, Q4).
    /// So a change made by another program (the reset of the admin password on the server PC) works within this time.
    /// </summary>
    public int AccountGateRefreshSeconds { get; set; }
}
