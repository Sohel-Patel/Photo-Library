using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Devices;

/// <summary>Why a pairing code was refused. The words are in <see cref="PairingService.MessageFor"/>.</summary>
public enum PairRefusal
{
    /// <summary>Unknown, badly formed, cancelled, or its account is locked or gone. One answer for all, so nothing leaks.</summary>
    NotValid,
    AlreadyUsed,
    Expired,
}

/// <summary>The answer of <see cref="PairingService.PairAsync"/>: either the logged-in device, or the reason for the refusal.</summary>
public sealed record PairResult(PairResponse? Response, PairRefusal Refusal);

/// <summary>
/// Pairing codes: a logged-in person makes a one-time code (shown as a QR code), a phone trades it for a login.
/// The rules (docs/tasks/3.5-qr-pairing.md, "Safety rules"): the database keeps only the hash of the code; it works once,
/// for <c>Auth:PairingCodeMinutes</c>, and only as the person who made it; a new code cancels that person's older ones;
/// using it is ONE database command, so two phones with the same code cannot both win. The code is never logged.
/// </summary>
public sealed class PairingService(
    PhotoLibraryDbContext db,
    UserManager<AppUser> users,
    TokenIssuer tokenIssuer,
    ServerSettingsService settings,
    IOptions<AuthOptions> authOptions,
    HttpsEndpoint https,
    RequestConnection connection,
    TimeProvider time,
    ILogger<PairingService> logger)
{
    /// <summary>Old rows are deleted when a new code is made (the table stays tiny, no background job).</summary>
    private static readonly TimeSpan KeepRows = TimeSpan.FromDays(1);

    /// <summary>Makes a new code for this person and cancels their older unused ones.</summary>
    public async Task<PairingCodeResponse> CreateAsync(Guid userId, string? userName, IReadOnlyList<string> addresses, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var serverId = await settings.GetServerIdAsync(cancellationToken)
            ?? throw new InvalidOperationException("The server has no id yet."); // made at start, before any request

        await db.PairingCodes
            .Where(c => c.UserId == userId && c.UsedAtUtc == null && c.CancelledAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CancelledAtUtc, now), cancellationToken);
        var oldest = now - KeepRows;
        await db.PairingCodes.Where(c => c.CreatedAtUtc < oldest).ExecuteDeleteAsync(cancellationToken);

        var code = PairingCodeGenerator.Create();
        var row = new PairingCode
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CodeHash = PairingCodeGenerator.Hash(code), // never the code itself
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(authOptions.Value.PairingCodeMinutes),
        };
        db.PairingCodes.Add(row);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Pairing code {PairingCodeId} made for '{UserName}' (works until {ExpiresAtUtc:u})", row.Id, userName, row.ExpiresAtUtc);
        return new PairingCodeResponse(
            row.Id,
            PairingLinkBuilder.Build(addresses, serverId, code, keyAddress: https.KeyAddress),
            addresses,
            new DateTimeOffset(row.ExpiresAtUtc, TimeSpan.Zero));
    }

    /// <summary>The state of one of MY codes, or null when there is no such code of mine (someone else's code looks the same).</summary>
    public async Task<PairingCodeStatusResponse?> GetStatusAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var row = await db.PairingCodes.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.UserId == userId, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var expires = new DateTimeOffset(row.ExpiresAtUtc, TimeSpan.Zero);
        if (row.UsedAtUtc is not null)
        {
            var device = row.DeviceId is { } deviceId
                ? await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == deviceId, cancellationToken)
                : null;
            return new PairingCodeStatusResponse(PairingCodeStates.Used, device?.Id, device?.Name, expires);
        }

        var state = row.CancelledAtUtc is not null ? PairingCodeStates.Cancelled
            : row.ExpiresAtUtc <= time.GetUtcNow().UtcDateTime ? PairingCodeStates.Expired
            : PairingCodeStates.Waiting;
        return new PairingCodeStatusResponse(state, null, null, expires);
    }

    /// <summary>
    /// Cancels one of MY codes if it was not used yet. False when there is no such code of mine. Cancelling a code that
    /// is already used, expired or cancelled is fine and changes nothing (the page cancels when it is left).
    /// </summary>
    public async Task<bool> CancelAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        if (!await db.PairingCodes.AnyAsync(c => c.Id == id && c.UserId == userId, cancellationToken))
        {
            return false;
        }

        var now = time.GetUtcNow().UtcDateTime;
        var cancelled = await db.PairingCodes
            .Where(c => c.Id == id && c.UserId == userId && c.UsedAtUtc == null && c.CancelledAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CancelledAtUtc, now), cancellationToken);
        if (cancelled > 0)
        {
            logger.LogInformation("Pairing code {PairingCodeId} cancelled", id);
        }

        return true;
    }

    /// <summary>A phone trades a code for a login. The new device is a normal one (refresh, logout and so on work as usual).</summary>
    public async Task<PairResult> PairAsync(PairRequest request, CancellationToken cancellationToken)
    {
        if (!PairingCodeGenerator.LooksValid(request.Code))
        {
            return Refuse(PairRefusal.NotValid, "the text is not a pairing code");
        }

        var hash = PairingCodeGenerator.Hash(request.Code);
        var row = await db.PairingCodes.AsNoTracking().SingleOrDefaultAsync(c => c.CodeHash == hash, cancellationToken);
        if (row is null)
        {
            return Refuse(PairRefusal.NotValid, "no such code");
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (RefusalFor(row, now) is { } early)
        {
            return Refuse(early, $"code {row.Id} is {early}");
        }

        var user = await users.FindByIdAsync(row.UserId.ToString());
        if (user is null || await users.IsLockedOutAsync(user) || user.DisabledAtUtc is not null || await users.GetRoleAsync(user) != Roles.User)
        {
            return Refuse(PairRefusal.NotValid, $"the account of code {row.Id} is missing, locked, turned off or the admin");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Use the code, but only if nobody used, cancelled or outlived it a moment ago. The check and the change are ONE
        // database command, so two phones with the same code cannot both win (same pattern as the refresh token).
        var claimed = await db.PairingCodes
            .Where(c => c.Id == row.Id && c.UsedAtUtc == null && c.CancelledAtUtc == null && c.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAtUtc, now), cancellationToken);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            var latest = await db.PairingCodes.AsNoTracking().SingleAsync(c => c.Id == row.Id, cancellationToken);
            var reason = RefusalFor(latest, now) ?? PairRefusal.NotValid;
            return Refuse(reason, $"code {row.Id} is {reason} (lost the race)");
        }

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
        var tokens = tokenIssuer.Issue(user, await users.GetRoleAsync(user), device.Id);
        await db.SaveChangesAsync(cancellationToken); // the device and its refresh token together
        await db.PairingCodes
            .Where(c => c.Id == row.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.DeviceId, device.Id), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Pairing code {PairingCodeId} used: '{UserName}' paired new device '{DeviceName}' ({DeviceId})",
            row.Id, user.UserName, device.Name, device.Id);
        return new PairResult(new PairResponse(tokens, user.UserName ?? ""), PairRefusal.NotValid);
    }

    /// <summary>The text the phone shows (and the server answers) for a refused code.</summary>
    public static string MessageFor(PairRefusal refusal) => refusal switch
    {
        PairRefusal.AlreadyUsed => "This code was already used.",
        PairRefusal.Expired => "This code has expired.",
        _ => "This code is not valid.",
    };

    /// <summary>Null when the code can still be used.</summary>
    private static PairRefusal? RefusalFor(PairingCode row, DateTime now) =>
        row.UsedAtUtc is not null ? PairRefusal.AlreadyUsed
        : row.CancelledAtUtc is not null ? PairRefusal.NotValid
        : row.ExpiresAtUtc <= now ? PairRefusal.Expired
        : null;

    private PairResult Refuse(PairRefusal refusal, string why)
    {
        logger.LogWarning("Pairing refused: {Why}", why); // never the code, only which kind of problem
        return new PairResult(null, refusal);
    }
}
