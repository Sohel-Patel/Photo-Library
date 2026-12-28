using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Auth;

/// <summary>
/// Task 4.10: the ONE code that gives the admin account a new password after it was forgotten, and signs out all its logins.
/// Used by the recovery code (<see cref="RecoveryCodeService"/>) and by the reset on the server PC (<c>AdminPasswordReset</c>,
/// another program). It only changes the database through the context it is given; the caller saves inside its own
/// transaction and tells an <see cref="AccountGate"/> in the same process. It touches nothing but this account's row and
/// its refresh tokens.
/// </summary>
public static class AdminSignOut
{
    /// <summary>
    /// The new password hash (the caller has checked the rules), the lockout of the login and of the recovery cleared,
    /// the sign-out epoch set to <paramref name="now"/> and every refresh token of the account revoked. Saves the changes.
    /// Returns how many refresh tokens ended.
    /// </summary>
    public static async Task<int> SetNewPasswordAsync(
        PhotoLibraryDbContext db,
        IPasswordHasher<AppUser> hasher,
        AppUser user,
        string newPassword,
        DateTime now,
        CancellationToken cancellationToken)
    {
        user.PasswordHash = hasher.HashPassword(user, newPassword);
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        user.RecoveryFailedCount = 0;
        user.RecoveryLockoutEndUtc = null;
        user.SignedOutAtUtc = now;
        await db.SaveChangesAsync(cancellationToken);

        return await db.RefreshTokens
            .Where(t => t.RevokedUtc == null && db.Devices.Any(d => d.Id == t.DeviceId && d.UserId == user.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedUtc, now), cancellationToken);
    }
}
