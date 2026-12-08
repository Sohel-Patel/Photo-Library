using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Data;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Devices;

/// <summary>Things a person does with their own devices (phones). Only the person's own devices are ever touched.</summary>
public sealed class DeviceService(PhotoLibraryDbContext db, LoginService login)
{
    /// <summary>
    /// Logs one of MY devices out ("That was not me"): its refresh token stops working at once. Its access token still
    /// works for at most <c>Auth:AccessTokenMinutes</c>, like after any logout. False when it is not my device.
    /// </summary>
    public async Task<bool> LogOutAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken)
    {
        if (!await db.Devices.AnyAsync(d => d.Id == deviceId && d.UserId == userId, cancellationToken))
        {
            return false;
        }

        await login.LogoutAsync(deviceId, cancellationToken);
        return true;
    }
}
