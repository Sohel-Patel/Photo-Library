using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Admin.Recovery;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Auth;

/// <summary>What <see cref="RecoveryCodeService.MakeNewAsync"/> did.</summary>
public enum MakeCodeOutcome
{
    Done,

    /// <summary>The current password was not right (it counts toward the lockout of the login).</summary>
    WrongPassword,

    /// <summary>The account is locked after too many wrong passwords.</summary>
    Locked,

    /// <summary>The account is not an admin.</summary>
    NotAdmin,
}

/// <summary>The answer of <see cref="RecoveryCodeService.MakeNewAsync"/>: the new code when it was made.</summary>
public sealed record MakeCodeResult(MakeCodeOutcome Outcome, string? Code = null);

/// <summary>The answer of <see cref="RecoveryCodeService.RecoverAsync"/>: the new code, or field errors, or the one plain refusal.</summary>
public sealed record RecoverResult(string? NewCode, IDictionary<string, string[]>? FieldErrors)
{
    public bool Succeeded => NewCode is not null;

    public static readonly RecoverResult NotRight = new(null, null);
}

/// <summary>
/// The admin's recovery code (task 4.10): made by the setup wizard and on the admin's Password page, used on the
/// "Forgot password?" page. Only the SHA-256 of a code is stored (<see cref="RecoveryCode"/>); the code itself is never
/// saved or logged. A use sets the new password, signs out every login of the admin (<see cref="AdminSignOut"/>) and makes
/// a new code. Wrong codes have their OWN lockout (<see cref="AppUser.RecoveryFailedCount"/>): they never lock the login,
/// and a login locked by wrong passwords never blocks the recovery.
/// </summary>
public sealed class RecoveryCodeService(
    UserManager<AppUser> users,
    PhotoLibraryDbContext db,
    AccountGate gate,
    TimeProvider time,
    IOptions<AuthOptions> auth,
    ILogger<RecoveryCodeService> logger)
{
    /// <summary>Gives a new admin account (not saved yet) its first code; returns the code to show once.</summary>
    public static string AssignFirstCode(AppUser user, DateTime now)
    {
        var code = RecoveryCode.Create();
        user.RecoveryCodeHash = RecoveryCode.Hash(code);
        user.RecoveryCodeCreatedAtUtc = now;
        return code;
    }

    /// <summary>Is there a code for this admin, and since when.</summary>
    public async Task<RecoveryCodeStatusResponse> GetStatusAsync(Guid adminId, CancellationToken cancellationToken)
    {
        var row = await db.Users.AsNoTracking()
            .Where(u => u.Id == adminId)
            .Select(u => new { u.RecoveryCodeHash, u.RecoveryCodeCreatedAtUtc })
            .SingleOrDefaultAsync(cancellationToken);
        return row?.RecoveryCodeHash is null
            ? new RecoveryCodeStatusResponse(false, null)
            : new RecoveryCodeStatusResponse(true, row.RecoveryCodeCreatedAtUtc);
    }

    /// <summary>
    /// A new code for the admin, after the current password (Q3). The old code stops working at once (its hash is overwritten).
    /// </summary>
    public async Task<MakeCodeResult> MakeNewAsync(Guid adminId, string currentPassword, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(adminId.ToString());
        if (user is null || await users.GetRoleAsync(user) != Roles.Admin)
        {
            return new MakeCodeResult(MakeCodeOutcome.NotAdmin);
        }

        if (await users.IsLockedOutAsync(user))
        {
            logger.LogWarning("New recovery code refused: account '{UserName}' is locked", user.UserName);
            return new MakeCodeResult(MakeCodeOutcome.Locked);
        }

        if (!await users.CheckPasswordAsync(user, currentPassword))
        {
            await users.AccessFailedAsync(user); // like a wrong password at login
            logger.LogWarning("New recovery code refused: wrong current password for '{UserName}'", user.UserName);
            return new MakeCodeResult(MakeCodeOutcome.WrongPassword);
        }

        await users.ResetAccessFailedCountAsync(user);
        var code = RecoveryCode.Create();
        user.RecoveryCodeHash = RecoveryCode.Hash(code);
        user.RecoveryCodeCreatedAtUtc = time.GetUtcNow().UtcDateTime;
        user.RecoveryFailedCount = 0;
        user.RecoveryLockoutEndUtc = null;
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("The admin '{UserName}' made a new recovery code. The old one stopped working", user.UserName);
        return new MakeCodeResult(MakeCodeOutcome.Done, code);
    }

    /// <summary>
    /// "Forgot password?" with the recovery code. The order matters: the new password is judged FIRST (its rules do not depend
    /// on the account, so this tells nobody whether a user name exists), and a refused password never uses up the code.
    /// Then an unknown name, a member, an admin without a code, a locked recovery and a wrong code all get the same answer.
    /// </summary>
    public async Task<RecoverResult> RecoverAsync(RecoverRequest request, string client, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var judged = await validator.ValidateAsync(users, new AppUser(), request.NewPassword);
            problems.AddRange(judged.Errors.Select(e => e.Description));
        }

        if (problems.Count > 0)
        {
            return new RecoverResult(null, new Dictionary<string, string[]> { ["newPassword"] = [.. problems] });
        }

        var now = time.GetUtcNow().UtcDateTime;
        var user = await users.FindByNameAsync(request.UserName.Trim());
        if (user is null)
        {
            logger.LogWarning("Recovery refused: unknown user name '{UserName}', from {Client}", request.UserName, client);
            return RecoverResult.NotRight;
        }

        if (await users.GetRoleAsync(user) != Roles.Admin || user.RecoveryCodeHash is null)
        {
            logger.LogWarning("Recovery refused: '{UserName}' has no recovery code (only the admin has one), from {Client}", user.UserName, client);
            return RecoverResult.NotRight;
        }

        if (user.RecoveryLockoutEndUtc is { } end)
        {
            if (end > now)
            {
                logger.LogWarning("Recovery refused: the recovery of '{UserName}' is locked after too many wrong codes, from {Client}", user.UserName, client);
                return RecoverResult.NotRight;
            }

            user.RecoveryLockoutEndUtc = null; // the wait is over: a fresh start
            user.RecoveryFailedCount = 0;
        }

        if (!RecoveryCode.Matches(request.RecoveryCode, user.RecoveryCodeHash))
        {
            user.RecoveryFailedCount++;
            if (user.RecoveryFailedCount >= auth.Value.MaxFailedLogins)
            {
                user.RecoveryFailedCount = 0;
                user.RecoveryLockoutEndUtc = now.AddMinutes(auth.Value.LockoutMinutes);
                logger.LogWarning("The recovery of '{UserName}' is now locked for {Minutes} minutes after too many wrong codes", user.UserName, auth.Value.LockoutMinutes);
            }

            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning("Recovery refused: wrong recovery code for '{UserName}', from {Client}", user.UserName, client);
            return RecoverResult.NotRight;
        }

        var newCode = RecoveryCode.Create();
        int ended;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            user.RecoveryCodeHash = RecoveryCode.Hash(newCode);
            user.RecoveryCodeCreatedAtUtc = now;
            ended = await AdminSignOut.SetNewPasswordAsync(db, users.PasswordHasher, user, request.NewPassword, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await gate.RefreshAsync(user.Id, cancellationToken);
        logger.LogInformation(
            "The admin password of '{UserName}' was set with the recovery code, from {Client}. All its logins were signed out ({Ended} refresh tokens ended). A new recovery code was made",
            user.UserName, client, ended);
        return new RecoverResult(newCode, null);
    }
}
