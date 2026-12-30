using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Data;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Admin;

/// <summary>The admin's part of the encrypted connections (task 5.4g): the phones, the switch, and closing the "new security key" warning.</summary>
public sealed class EncryptionAdminService(
    PhotoLibraryDbContext db,
    HttpsEndpoint https,
    EncryptedOnlySwitch encryptedOnly,
    ServerSettingsService settings,
    ServerIdentityKey identityKey,
    IOptions<PhotoLibraryOptions> options,
    TimeProvider time,
    ILogger<EncryptionAdminService> logger)
{
    public const string NotRunning = "Encrypted connections are not running on this server, so every phone would be refused. Put that right first.";

    public const string NotFromHere =
        "Turn this on in the web page on the server PC. On this computer the page would stop working at once.";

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
            https.Port is not null,
            encryptedOnly.IsOn,
            [.. phones
                .Select(p => new PhoneConnection(
                    p.UserName ?? "",
                    p.Name,
                    p.LastEncryptedUtc is { } encrypted && encrypted >= (p.LastSeenUtc ?? encrypted),
                    p.LastSeenUtc is { } seen ? new DateTimeOffset(DateTime.SpecifyKind(seen, DateTimeKind.Utc)) : null))
                .OrderBy(p => p.IsEncrypted).ThenBy(p => p.UserName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.PhoneName, StringComparer.OrdinalIgnoreCase)],
            options.Value.Port);
    }

    /// <summary>Null when done, else why not. Turning it off always works.</summary>
    /// <param name="remote">The address of the connection.</param>
    public async Task<string?> SetAsync(bool onlyEncrypted, IPAddress? remote, string? byAdmin, CancellationToken cancellationToken)
    {
        if (onlyEncrypted && https.Port is null)
        {
            return NotRunning;
        }

        if (onlyEncrypted && !EncryptedOnlyRule.IsFromThisComputer(remote))
        {
            return NotFromHere;
        }

        await settings.SetEncryptedOnlyAsync(onlyEncrypted, cancellationToken);
        encryptedOnly.IsOn = onlyEncrypted; // after the database: a failed save changes nothing
        logger.LogInformation("Admin '{AdminName}' turned 'Only encrypted connections for phones' {State}", byAdmin, onlyEncrypted ? "on" : "off");
        return null;
    }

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
