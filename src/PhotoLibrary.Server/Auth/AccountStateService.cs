using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Auth;

/// <summary>
/// The only code that turns an account off or on and signs its phones out (task 4.6d; the admin's pages and endpoints that
/// call it come in 4.6e). Every change goes to the database and then to the <see cref="AccountGate"/>, so it works on the
/// very next request. It never touches a photo or a file. Only members can be changed: the admin cannot turn off or sign
/// out its own account here (rule 7 of the plan).
/// </summary>
public sealed class AccountStateService(
    PhotoLibraryDbContext db,
    AccountGate gate,
    TimeProvider time,
    ILogger<AccountStateService> logger)
{
    /// <summary>What happened. <see cref="NotAMember"/> covers an unknown id and the admin account.</summary>
    public enum Outcome
    {
        Done,
        NotAMember,
    }

    /// <summary>
    /// Turns a member off: it cannot log in, refresh or pair, and every token and signed link made before now stops working.
    /// Already off: nothing changes, the first date is kept.
    /// </summary>
    public async Task<Outcome> DisableAsync(Guid userId, string? byAdmin, CancellationToken cancellationToken)
    {
        if (!await IsMemberAsync(userId, cancellationToken))
        {
            return Outcome.NotAMember;
        }

        var now = time.GetUtcNow().UtcDateTime;
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        user.DisabledAtUtc ??= now;
        user.SignedOutAtUtc = now;
        await db.SaveChangesAsync(cancellationToken);

        await RevokeAllRefreshTokensAsync(userId, now, cancellationToken);
        await db.PairingCodes
            .Where(c => c.UserId == userId && c.UsedAtUtc == null && c.CancelledAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CancelledAtUtc, now), cancellationToken);
        await gate.RefreshAsync(userId, cancellationToken);

        logger.LogInformation("Admin '{AdminName}' turned off the account '{UserName}'", byAdmin, user.UserName);
        return Outcome.Done;
    }

    /// <summary>Turns a member on again. The phones stay signed out: the member logs in with the password.</summary>
    public async Task<Outcome> EnableAsync(Guid userId, string? byAdmin, CancellationToken cancellationToken)
    {
        if (!await IsMemberAsync(userId, cancellationToken))
        {
            return Outcome.NotAMember;
        }

        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        user.DisabledAtUtc = null;
        await db.SaveChangesAsync(cancellationToken);
        await gate.RefreshAsync(userId, cancellationToken);

        logger.LogInformation("Admin '{AdminName}' turned on the account '{UserName}'", byAdmin, user.UserName);
        return Outcome.Done;
    }

    /// <summary>
    /// "Sign out of all phones": every refresh token of the member ends, and every access token and signed link made before now
    /// stops working. Returns how many phones were signed out (null for a user who is not a member).
    /// </summary>
    public async Task<int?> SignOutAllAsync(Guid userId, string? byAdmin, CancellationToken cancellationToken)
    {
        if (!await IsMemberAsync(userId, cancellationToken))
        {
            return null;
        }

        var now = time.GetUtcNow().UtcDateTime;
        var phones = await db.RefreshTokens
            .Where(t => t.RevokedUtc == null && t.ExpiresUtc > now && db.Devices.Any(d => d.Id == t.DeviceId && d.UserId == userId))
            .Select(t => t.DeviceId)
            .Distinct()
            .CountAsync(cancellationToken);

        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        user.SignedOutAtUtc = now;
        await db.SaveChangesAsync(cancellationToken);
        await RevokeAllRefreshTokensAsync(userId, now, cancellationToken);
        await gate.RefreshAsync(userId, cancellationToken);

        logger.LogInformation("Admin '{AdminName}' signed '{UserName}' out of all phones ({Phones} phones)", byAdmin, user.UserName, phones);
        return phones;
    }

    private async Task<bool> IsMemberAsync(Guid userId, CancellationToken cancellationToken)
    {
        var state = await gate.RefreshAsync(userId, cancellationToken); // fresh from the database, not from memory
        return state is { Role: Roles.User };
    }

    private Task RevokeAllRefreshTokensAsync(Guid userId, DateTime now, CancellationToken cancellationToken) =>
        db.RefreshTokens
            .Where(t => t.RevokedUtc == null && db.Devices.Any(d => d.Id == t.DeviceId && d.UserId == userId))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedUtc, now), cancellationToken);
}
