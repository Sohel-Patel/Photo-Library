using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Networking;

namespace PhotoLibrary.Server.Auth;

/// <summary>Why a login or a refresh was refused. <see cref="Wrong"/> gives no reason to the caller.</summary>
public enum AuthRefusal
{
    None,

    /// <summary>Unknown user, wrong password, locked, unknown or used refresh token: one plain 401, nothing to learn from it.</summary>
    Wrong,

    /// <summary>The right password of the admin, from the phone app (403 <see cref="AuthReasons.AdminNotOnPhone"/>).</summary>
    AdminNotOnPhone,

    /// <summary>The account is turned off (login: 403 after a right password; refresh: 401, both <see cref="AuthReasons.AccountDisabled"/>).</summary>
    AccountDisabled,
}

/// <summary>The answer of login and refresh: the tokens, or the reason for the refusal.</summary>
public sealed record AuthResult(TokenResponse? Tokens, AuthRefusal Refusal)
{
    public static AuthResult Refused(AuthRefusal refusal) => new(null, refusal);
}

/// <summary>
/// Login (user name + password) and refresh (old refresh token -> new token pair).
/// A wrong password, an unknown user and a locked account all look the same to the caller (a plain 401), so an attacker
/// cannot learn which user names exist. The two other refusals are only given AFTER the password was right.
/// </summary>
public sealed class LoginService(
    UserManager<AppUser> userManager,
    PhotoLibraryDbContext db,
    TokenIssuer tokenIssuer,
    RequestConnection connection,
    TimeProvider time,
    ILogger<LoginService> logger)
{
    public async Task<AuthResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByNameAsync(request.UserName.Trim());
        if (user is null)
        {
            logger.LogWarning("Login failed: unknown user name '{UserName}'", request.UserName);
            return AuthResult.Refused(AuthRefusal.Wrong);
        }

        if (await userManager.IsLockedOutAsync(user))
        {
            logger.LogWarning("Login refused: account '{UserName}' is locked", user.UserName);
            return AuthResult.Refused(AuthRefusal.Wrong);
        }

        if (!await userManager.CheckPasswordAsync(user, request.Password))
        {
            // Counts the failure. After MaxFailedLogins failures in a row, Identity locks the account.
            await userManager.AccessFailedAsync(user);
            logger.LogWarning("Login failed: wrong password for '{UserName}'", user.UserName);
            if (await userManager.IsLockedOutAsync(user))
            {
                logger.LogWarning("Account '{UserName}' is now locked after too many wrong passwords", user.UserName);
            }
            return AuthResult.Refused(AuthRefusal.Wrong);
        }

        await userManager.ResetAccessFailedCountAsync(user);

        // The password was right, so now the person may hear why they are not let in.
        if (user.DisabledAtUtc is not null)
        {
            logger.LogWarning("Login refused: account '{UserName}' is turned off", user.UserName);
            return AuthResult.Refused(AuthRefusal.AccountDisabled);
        }

        var role = await userManager.GetRoleAsync(user);
        if (role == Roles.Admin && request.Client == LoginClients.Phone)
        {
            // No device and no token are made: the admin account is for the server only.
            logger.LogWarning("Login refused: the admin account '{UserName}' tried to log in on the phone app", user.UserName);
            return AuthResult.Refused(AuthRefusal.AdminNotOnPhone);
        }

        // Every login is a new device with its own refresh token, so one device can be logged out alone.
        var now = time.GetUtcNow().UtcDateTime;
        var device = new Device
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Name = request.DeviceName.Trim(),
            CreatedAtUtc = now,
            LastSeenUtc = now,
            LastEncryptedUtc = connection.EncryptedAt(now),
        };
        db.Devices.Add(device);
        var tokens = tokenIssuer.Issue(user, role, device.Id);
        await db.SaveChangesAsync(cancellationToken); // saves the device and its refresh token together

        logger.LogInformation("'{UserName}' logged in on new device '{DeviceName}' ({DeviceId})", user.UserName, device.Name, device.Id);
        return new AuthResult(tokens, AuthRefusal.None);
    }

    public async Task<AuthResult> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken)
    {
        var hash = RefreshTokenGenerator.Hash(request.RefreshToken);
        var stored = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (stored is null)
        {
            logger.LogWarning("Refresh failed: unknown token");
            return AuthResult.Refused(AuthRefusal.Wrong);
        }

        var now = time.GetUtcNow().UtcDateTime;

        // An account that was turned off has its refresh tokens revoked, so this look comes FIRST: the app then says
        // "This account is turned off" and not just "log in again". (Only a holder of a real token of this server gets here.)
        var device = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == stored.DeviceId, cancellationToken);
        var user = await userManager.FindByIdAsync(device.UserId.ToString());
        if (user?.DisabledAtUtc is not null)
        {
            logger.LogWarning("Refresh refused: the account of device {DeviceId} is turned off", device.Id);
            return AuthResult.Refused(AuthRefusal.AccountDisabled);
        }

        if (stored.RevokedUtc is not null)
        {
            // This token was already used once. Either the real app or a thief has a copy,
            // and we cannot tell which. To be safe, log the whole device out.
            await RevokeAllTokensOfDeviceAsync(stored.DeviceId, now, cancellationToken);
            logger.LogWarning("Refresh token reused on device {DeviceId}. The device is logged out", stored.DeviceId);
            return AuthResult.Refused(AuthRefusal.Wrong);
        }

        if (stored.ExpiresUtc <= now)
        {
            logger.LogInformation("Refresh failed: token of device {DeviceId} has expired", stored.DeviceId);
            return AuthResult.Refused(AuthRefusal.Wrong);
        }

        if (user is null || await userManager.IsLockedOutAsync(user))
        {
            logger.LogWarning("Refresh refused: the account of device {DeviceId} is missing or locked", device.Id);
            return AuthResult.Refused(AuthRefusal.Wrong);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Revoke the old token, but only if nobody revoked it a moment ago. The check and the
        // change are one database command, so two requests with the same token cannot both win.
        var revoked = await db.RefreshTokens
            .Where(t => t.Id == stored.Id && t.RevokedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedUtc, now), cancellationToken);
        if (revoked == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            await RevokeAllTokensOfDeviceAsync(device.Id, now, cancellationToken);
            logger.LogWarning("Refresh token used twice at the same moment on device {DeviceId}. The device is logged out", device.Id);
            return AuthResult.Refused(AuthRefusal.Wrong);
        }

        var tokens = tokenIssuer.Issue(user, await userManager.GetRoleAsync(user), device.Id);
        var encryptedAt = connection.EncryptedAt(now);
        await db.Devices
            .Where(d => d.Id == device.Id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(d => d.LastSeenUtc, now).SetProperty(d => d.LastEncryptedUtc, d => encryptedAt ?? d.LastEncryptedUtc),
                cancellationToken); // "last seen", and how
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AuthResult(tokens, AuthRefusal.None);
    }

    /// <summary>
    /// Logs one device out: its refresh token stops working, so it cannot get new access tokens.
    /// Its current access token still works until it ends (at most AccessTokenMinutes); it cannot be revoked.
    /// Other devices of the same user stay logged in.
    /// </summary>
    public async Task LogoutAsync(Guid deviceId, CancellationToken cancellationToken)
    {
        await RevokeAllTokensOfDeviceAsync(deviceId, time.GetUtcNow().UtcDateTime, cancellationToken);
        logger.LogInformation("Device {DeviceId} logged out", deviceId);
    }

    private Task RevokeAllTokensOfDeviceAsync(Guid deviceId, DateTime now, CancellationToken cancellationToken) =>
        db.RefreshTokens
            .Where(t => t.DeviceId == deviceId && t.RevokedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedUtc, now), cancellationToken);
}
