using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Auth;

/// <summary>
/// Login (user name + password) and refresh (old refresh token -> new token pair).
/// Both return null when the request is refused. The caller then answers 401 and gives
/// no reason, so an attacker cannot learn which user names exist.
/// </summary>
public sealed class LoginService(
    UserManager<AppUser> userManager,
    PhotoLibraryDbContext db,
    TokenIssuer tokenIssuer,
    TimeProvider time,
    ILogger<LoginService> logger)
{
    public async Task<TokenResponse?> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var user = await userManager.FindByNameAsync(request.UserName.Trim());
        if (user is null)
        {
            logger.LogWarning("Login failed: unknown user name '{UserName}'", request.UserName);
            return null;
        }

        if (await userManager.IsLockedOutAsync(user))
        {
            logger.LogWarning("Login refused: account '{UserName}' is locked", user.UserName);
            return null;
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
            return null;
        }

        await userManager.ResetAccessFailedCountAsync(user);

        // Every login is a new device with its own refresh token, so one device can be logged out alone.
        var device = new Device
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Name = request.DeviceName.Trim(),
            CreatedAtUtc = time.GetUtcNow().UtcDateTime,
            LastSeenUtc = time.GetUtcNow().UtcDateTime,
        };
        db.Devices.Add(device);
        var tokens = tokenIssuer.Issue(user, await userManager.GetRoleAsync(user), device.Id);
        await db.SaveChangesAsync(cancellationToken); // saves the device and its refresh token together

        logger.LogInformation("'{UserName}' logged in on new device '{DeviceName}' ({DeviceId})", user.UserName, device.Name, device.Id);
        return tokens;
    }

    public async Task<TokenResponse?> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken)
    {
        var hash = RefreshTokenGenerator.Hash(request.RefreshToken);
        var stored = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (stored is null)
        {
            logger.LogWarning("Refresh failed: unknown token");
            return null;
        }

        var now = time.GetUtcNow().UtcDateTime;

        if (stored.RevokedUtc is not null)
        {
            // This token was already used once. Either the real app or a thief has a copy,
            // and we cannot tell which. To be safe, log the whole device out.
            await RevokeAllTokensOfDeviceAsync(stored.DeviceId, now, cancellationToken);
            logger.LogWarning("Refresh token reused on device {DeviceId}. The device is logged out", stored.DeviceId);
            return null;
        }

        if (stored.ExpiresUtc <= now)
        {
            logger.LogInformation("Refresh failed: token of device {DeviceId} has expired", stored.DeviceId);
            return null;
        }

        var device = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == stored.DeviceId, cancellationToken);
        var user = await userManager.FindByIdAsync(device.UserId.ToString());
        if (user is null || await userManager.IsLockedOutAsync(user))
        {
            logger.LogWarning("Refresh refused: the account of device {DeviceId} is missing or locked", device.Id);
            return null;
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
            return null;
        }

        var tokens = tokenIssuer.Issue(user, await userManager.GetRoleAsync(user), device.Id);
        await db.Devices
            .Where(d => d.Id == device.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenUtc, now), cancellationToken); // "last seen"
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return tokens;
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
