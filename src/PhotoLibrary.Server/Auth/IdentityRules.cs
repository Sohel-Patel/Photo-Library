using Microsoft.AspNetCore.Identity;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Auth;

/// <summary>
/// The password, user name and lockout rules of ASP.NET Core Identity, in ONE place (task 4.10): used by the server
/// (<see cref="AuthSetup"/>) and by the reset of the admin password on the server PC, so a new password follows the same
/// rules everywhere.
/// </summary>
public static class IdentityRules
{
    public static void Configure(IdentityOptions identity, AuthOptions auth)
    {
        // The only password rule is the length (decided in the plan).
        identity.Password.RequiredLength = auth.MinPasswordLength;
        identity.Password.RequireDigit = false;
        identity.Password.RequireLowercase = false;
        identity.Password.RequireUppercase = false;
        identity.Password.RequireNonAlphanumeric = false;
        identity.Password.RequiredUniqueChars = 1;

        // Identity's own list has no space. Family names such as "Anna B" need one (task 4.6b, Q8). Nothing else is added;
        // the stricter rules for family names are in MemberNameRules.
        identity.User.AllowedUserNameCharacters += " ";

        identity.Lockout.AllowedForNewUsers = true;
        identity.Lockout.MaxFailedAccessAttempts = auth.MaxFailedLogins;
        identity.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(auth.LockoutMinutes);
    }
}
