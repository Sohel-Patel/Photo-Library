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
}
