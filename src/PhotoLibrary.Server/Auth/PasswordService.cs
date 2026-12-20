using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Auth;

/// <summary>The answer of <see cref="PasswordService.ChangeOwnAsync"/>: done, or the problems per field.</summary>
public sealed record ChangePasswordResult(IDictionary<string, string[]>? FieldErrors)
{
    public bool Succeeded => FieldErrors is null;
}

/// <summary>
/// "Change my own password" (task 4.6d, plan answer Q6) for every account, the admin too. The other phones and browsers of the
/// account are signed out (their refresh tokens end); the device that asks stays logged in.
/// </summary>
public sealed class PasswordService(
    UserManager<AppUser> users,
    PhotoLibraryDbContext db,
    TimeProvider time,
    ILogger<PasswordService> logger)
{
    public const string WrongCurrentMessage = "The current password is not right.";
    public const string LockedMessage = "Too many wrong passwords. Wait a while and try again.";

    public async Task<ChangePasswordResult> ChangeOwnAsync(
        Guid userId, Guid deviceId, ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return Problem("currentPassword", WrongCurrentMessage);
        }

        if (await users.IsLockedOutAsync(user))
        {
            logger.LogWarning("Password change refused: account '{UserName}' is locked", user.UserName);
            return Problem("currentPassword", LockedMessage);
        }

        var changed = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!changed.Succeeded)
        {
            if (changed.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.PasswordMismatch)))
            {
                // A wrong current password counts like a wrong password at login (the lockout is per account).
                await users.AccessFailedAsync(user);
                logger.LogWarning("Password change refused: wrong current password for '{UserName}'", user.UserName);
                return Problem("currentPassword", WrongCurrentMessage);
            }

            logger.LogInformation("Password change refused: the new password was not accepted for '{UserName}'", user.UserName);
            return new ChangePasswordResult(new Dictionary<string, string[]>
            {
                ["newPassword"] = [.. changed.Errors.Select(e => e.Description)],
            });
        }

        await users.ResetAccessFailedCountAsync(user);

        // Every other phone and browser of this account is signed out; this device keeps its refresh token.
        var now = time.GetUtcNow().UtcDateTime;
        var others = await db.RefreshTokens
            .Where(t => t.RevokedUtc == null && t.DeviceId != deviceId
                        && db.Devices.Any(d => d.Id == t.DeviceId && d.UserId == userId))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedUtc, now), cancellationToken);

        logger.LogInformation("'{UserName}' changed their own password ({Others} other refresh tokens ended)", user.UserName, others);
        return new ChangePasswordResult(null);
    }

    private static ChangePasswordResult Problem(string field, string message) =>
        new(new Dictionary<string, string[]> { [field] = [message] });
}
