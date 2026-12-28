using Microsoft.AspNetCore.Identity;

namespace PhotoLibrary.Data.Entities;

/// <summary>
/// A person with an account on this server. User name, password hash, lockout and roles
/// come from ASP.NET Core Identity; we only add what Identity does not have.
/// </summary>
public class AppUser : IdentityUser<Guid>
{
    /// <summary>The most this user may store, in bytes. Null means no per-user limit.</summary>
    public long? QuotaBytes { get; set; }

    /// <summary>
    /// When the admin turned this account off. Null means the account is on. This is not Identity's lockout:
    /// that one is for wrong passwords and ends by itself; this one stays until the admin turns the account on.
    /// </summary>
    public DateTime? DisabledAtUtc { get; set; }

    /// <summary>
    /// "Sign out of all phones": tokens and signed links made before this time stop working.
    /// Null means it never happened.
    /// </summary>
    public DateTime? SignedOutAtUtc { get; set; }

    /// <summary>When the account was made. Null for accounts made before version 0.2.0.</summary>
    public DateTime? CreatedAtUtc { get; set; }

    /// <summary>
    /// SHA-256 of the admin's recovery code (task 4.10; 64 lowercase hex characters), never the code itself.
    /// Null for members and for an admin that has no code yet.
    /// </summary>
    public string? RecoveryCodeHash { get; set; }

    /// <summary>When the current recovery code was made. Null when there is none.</summary>
    public DateTime? RecoveryCodeCreatedAtUtc { get; set; }

    /// <summary>Wrong recovery codes in a row. Its own counter: a wrong code never locks the normal login.</summary>
    public int RecoveryFailedCount { get; set; }

    /// <summary>Until when the recovery is locked after too many wrong codes. Null when it is not locked.</summary>
    public DateTime? RecoveryLockoutEndUtc { get; set; }
}
