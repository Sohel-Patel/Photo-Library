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
}
