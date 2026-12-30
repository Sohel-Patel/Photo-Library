using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Settings;

/// <summary>The keys used in the <c>ServerSetting</c> table.</summary>
public static class ServerSettingKeys
{
    public const string ServerName = "ServerName";

    /// <summary>The storage limit chosen in the setup wizard (a whole number of GB). Not saved when there is no limit.</summary>
    public const string MaxStorageGb = "MaxStorageGb";

    /// <summary>The server's random id (a Guid), made once at the first start. See <c>ServerInfoResponse.ServerId</c>.</summary>
    public const string ServerId = "ServerId";

    /// <summary>The fingerprint of the server key this library had first (task 5.4b), to notice a new one.</summary>
    public const string KeyFingerprint = "KeyFingerprint";

    /// <summary>The fingerprint of the new key whose warning the admin closed (task 5.4g).</summary>
    public const string NewKeyWarningClosedFor = "NewKeyWarningClosedFor";

    /// <summary>"true" while the admin's switch "Only encrypted connections for phones" is on (task 5.4g). Not there: off.</summary>
    public const string EncryptedOnly = "EncryptedOnly";
}

/// <summary>
/// Reads and writes the choices of the setup wizard (server name, storage limit). They are saved in the database,
/// which is inside the storage folder, so they move with the library when the folder is copied.
/// </summary>
public sealed class ServerSettingsService(PhotoLibraryDbContext db, IOptions<PhotoLibraryOptions> options)
{
    /// <summary>The name the owner gave this server, or null before setup.</summary>
    public Task<string?> GetServerNameAsync(CancellationToken cancellationToken) =>
        GetAsync(ServerSettingKeys.ServerName, cancellationToken);

    /// <summary>
    /// The storage limit in GB that is in force, or null for no limit. A limit in the config file
    /// (<c>MaxStorageGb</c>) wins: whoever runs the server decides, not the wizard.
    /// </summary>
    public async Task<int?> GetEffectiveMaxStorageGbAsync(CancellationToken cancellationToken)
    {
        if (options.Value.MaxStorageGb is { } fromConfig)
        {
            return fromConfig;
        }

        var text = await GetAsync(ServerSettingKeys.MaxStorageGb, cancellationToken);
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var gb) && gb > 0 ? gb : null;
    }

    /// <summary>The server's id, or null if it was not made yet (only before <see cref="EnsureServerIdAsync"/> ran at start).</summary>
    public async Task<Guid?> GetServerIdAsync(CancellationToken cancellationToken) =>
        Guid.TryParse(await GetAsync(ServerSettingKeys.ServerId, cancellationToken), out var id) ? id : null;

    /// <summary>
    /// Makes the server's id if there is none yet, and returns it. Called once at start-up (see
    /// <see cref="ServerIdHostedService"/>), never from a request: two requests at the same moment must not make two ids.
    /// </summary>
    public async Task<Guid> EnsureServerIdAsync(CancellationToken cancellationToken)
    {
        if (await GetServerIdAsync(cancellationToken) is { } existing)
        {
            return existing;
        }

        var id = Guid.NewGuid();
        await SetAsync(ServerSettingKeys.ServerId, id.ToString("D"), cancellationToken);
        return id;
    }

    public Task<string?> GetKeyFingerprintAsync(CancellationToken cancellationToken) =>
        GetAsync(ServerSettingKeys.KeyFingerprint, cancellationToken);

    public Task SetKeyFingerprintAsync(string fingerprint, CancellationToken cancellationToken) =>
        SetAsync(ServerSettingKeys.KeyFingerprint, fingerprint, cancellationToken);

    public Task<string?> GetNewKeyWarningClosedForAsync(CancellationToken cancellationToken) =>
        GetAsync(ServerSettingKeys.NewKeyWarningClosedFor, cancellationToken);

    public Task SetNewKeyWarningClosedForAsync(string fingerprint, CancellationToken cancellationToken) =>
        SetAsync(ServerSettingKeys.NewKeyWarningClosedFor, fingerprint, cancellationToken);

    public async Task<bool> GetEncryptedOnlyAsync(CancellationToken cancellationToken) =>
        await GetAsync(ServerSettingKeys.EncryptedOnly, cancellationToken) == "true";

    public Task SetEncryptedOnlyAsync(bool on, CancellationToken cancellationToken) =>
        SetAsync(ServerSettingKeys.EncryptedOnly, on ? "true" : "false", cancellationToken);

    public Task SetServerNameAsync(string name, CancellationToken cancellationToken) =>
        SetAsync(ServerSettingKeys.ServerName, name, cancellationToken);

    /// <summary>Saves the limit chosen in the wizard. Null (no limit) saves nothing.</summary>
    public Task SetMaxStorageGbAsync(int? gigabytes, CancellationToken cancellationToken) =>
        gigabytes is { } gb
            ? SetAsync(ServerSettingKeys.MaxStorageGb, gb.ToString(CultureInfo.InvariantCulture), cancellationToken)
            : Task.CompletedTask;

    private Task<string?> GetAsync(string key, CancellationToken cancellationToken) =>
        db.ServerSettings
            .AsNoTracking()
            .Where(setting => setting.Key == key)
            .Select(setting => (string?)setting.Value)
            .SingleOrDefaultAsync(cancellationToken);

    // Saves at once. SetupService calls this inside its transaction, so a failed setup saves none of it.
    private async Task SetAsync(string key, string value, CancellationToken cancellationToken)
    {
        var setting = await db.ServerSettings.SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        if (setting is null)
        {
            db.ServerSettings.Add(new ServerSetting { Key = key, Value = value });
        }
        else
        {
            setting.Value = value;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
