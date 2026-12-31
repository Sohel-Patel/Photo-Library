using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Data;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Admin;

/// <summary>The admin's part of the encrypted connections (task 5.4): the phones to update, the web address, and the "new security key" warning.</summary>
public sealed class EncryptionAdminService(
    PhotoLibraryDbContext db,
    HttpsEndpoint https,
    PhoneAddressService phoneAddresses,
    ServerSettingsService settings,
    ServerIdentityKey identityKey,
    TimeProvider time,
    ILogger<EncryptionAdminService> logger)
{
    public async Task<EncryptionResponse> ReadAsync(CancellationToken cancellationToken)
    {
        // The same phones as the number on the users page: a login that is not revoked and not over, no browsers.
        var now = time.GetUtcNow().UtcDateTime;
        var phones = await (from device in db.Devices.AsNoTracking()
                            join user in db.Users on device.UserId equals user.Id
                            where db.RefreshTokens.Any(t => t.DeviceId == device.Id && t.RevokedUtc == null && t.ExpiresUtc > now)
                                && !device.Name.StartsWith(DeviceKinds.WebPrefix) && device.Name != DeviceKinds.WebUnknown
                            select new { user.UserName, device.Name, device.LastSeenUtc, device.LastEncryptedUtc })
            .ToListAsync(cancellationToken);

        return new EncryptionResponse(
            [.. phones
                .Where(p => !(p.LastEncryptedUtc is { } encrypted && encrypted >= (p.LastSeenUtc ?? encrypted)))
                .Select(p => new PhoneConnection(
                    p.UserName ?? "",
                    p.Name,
                    p.LastSeenUtc is { } seen ? new DateTimeOffset(DateTime.SpecifyKind(seen, DateTimeKind.Utc)) : null))
                .OrderBy(p => p.UserName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.PhoneName, StringComparer.OrdinalIgnoreCase)],
            WebAddresses());
    }

    private IReadOnlyList<string> WebAddresses() =>
        https.Port is { } port
            ? [.. phoneAddresses.Get().Addresses.Select(a => new UriBuilder(Uri.UriSchemeHttps, new Uri(a).Host, port).Uri.AbsoluteUri)]
            : [];

    /// <summary>The admin knows that every phone must be connected again. The warning comes back only when the key changes again.</summary>
    public async Task CloseNewKeyWarningAsync(string? byAdmin, CancellationToken cancellationToken)
    {
        if (!identityKey.IsReplaced || identityKey.Fingerprint is not { } fingerprint)
        {
            return;
        }

        await settings.SetNewKeyWarningClosedForAsync(fingerprint, cancellationToken);
        identityKey.NewKeyIsKnown = true;
        logger.LogInformation("Admin '{AdminName}' closed the warning about the new security key", byAdmin);
    }
}
