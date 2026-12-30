using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Contracts.Invites;
using PhotoLibrary.Core.Accounts;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Devices;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Invites;

/// <summary>Why an invite was refused. The words are in <see cref="InviteService.MessageFor"/>.</summary>
public enum InviteRefusal
{
    /// <summary>Unknown or badly formed. One answer for both, so nothing leaks.</summary>
    NotValid,
    AlreadyUsed,
    Expired,
    Cancelled,
}

/// <summary>The answer of <see cref="InviteService.PeekAsync"/>: the facts for the phone, or the reason for the refusal.</summary>
public sealed record InvitePeekResult(InvitePeekResponse? Response, InviteRefusal Refusal);

/// <summary>
/// The answer of <see cref="InviteService.AcceptAsync"/>: the logged-in phone, or the invite's refusal, or the
/// field-by-field problems with the name or the password (the invite is then NOT used up).
/// </summary>
public sealed record InviteAcceptResult(PairResponse? Response, InviteRefusal Refusal, IDictionary<string, string[]>? FieldErrors);

/// <summary>
/// Invites: the admin makes a one-time code (shown as a QR code), a new family member trades it for an account.
/// The rules are the same as for pairing codes (<see cref="PairingService"/>): the database keeps only the hash of the code;
/// it works once and for <c>Auth:InviteMinutes</c>; using it is ONE database command, so two phones with the same code cannot
/// both win; the code is never logged. Unlike pairing codes, several invites can be open at once, and an invite always
/// makes a normal member, never an admin.
/// </summary>
public sealed class InviteService(
    PhotoLibraryDbContext db,
    UserManager<AppUser> users,
    TokenIssuer tokenIssuer,
    ServerSettingsService settings,
    IOptions<AuthOptions> authOptions,
    HttpsEndpoint https,
    RequestConnection connection,
    TimeProvider time,
    ILogger<InviteService> logger)
{
    /// <summary>Old rows are deleted when a new invite is made (the table stays small, no background job).</summary>
    private static readonly TimeSpan KeepRowsAfterEnd = TimeSpan.FromDays(30);

    /// <summary>Makes a new invite. The label is the admin's own note (trimmed; empty means none).</summary>
    public async Task<InviteCreatedResponse> CreateAsync(
        Guid adminId, string? adminName, string? label, IReadOnlyList<string> addresses, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var serverId = await settings.GetServerIdAsync(cancellationToken)
            ?? throw new InvalidOperationException("The server has no id yet."); // made at start, before any request

        var oldest = now - KeepRowsAfterEnd;
        await db.Invites.Where(i => i.ExpiresAtUtc < oldest).ExecuteDeleteAsync(cancellationToken);

        var code = PairingCodeGenerator.Create();
        var row = new Invite
        {
            Id = Guid.NewGuid(),
            CreatedByUserId = adminId,
            CodeHash = PairingCodeGenerator.Hash(code), // never the code itself
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(authOptions.Value.InviteMinutes),
        };
        db.Invites.Add(row);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Admin '{AdminName}' made invite {InviteId} (label '{Label}', works until {ExpiresAtUtc:u})",
            adminName, row.Id, row.Label, row.ExpiresAtUtc);
        return new InviteCreatedResponse(
            row.Id,
            PairingLinkBuilder.Build(addresses, serverId, code, "invite", https.KeyAddress),
            addresses,
            new DateTimeOffset(row.ExpiresAtUtc, TimeSpan.Zero));
    }

    /// <summary>The open and recent invites, newest first. Never the code.</summary>
    public async Task<IReadOnlyList<InviteListItem>> ListAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var rows = await db.Invites.AsNoTracking().OrderByDescending(i => i.CreatedAtUtc).ToListAsync(cancellationToken);

        var memberIds = rows.Where(r => r.UsedByUserId is not null).Select(r => r.UsedByUserId!.Value).Distinct().ToList();
        var memberNames = await db.Users.AsNoTracking()
            .Where(u => memberIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.UserName, cancellationToken);

        return rows.Select(row => new InviteListItem(
            row.Id,
            row.Label,
            new DateTimeOffset(row.CreatedAtUtc, TimeSpan.Zero),
            new DateTimeOffset(row.ExpiresAtUtc, TimeSpan.Zero),
            StateOf(row, now),
            row.UsedByUserId is { } memberId && memberNames.TryGetValue(memberId, out var name) ? name : null)).ToList();
    }

    /// <summary>The result of cancelling.</summary>
    public enum CancelOutcome
    {
        /// <summary>Cancelled now, or it was already cancelled or over: nothing more to do.</summary>
        Done,
        NotFound,

        /// <summary>A phone used it already: a member exists, cancelling would mean nothing.</summary>
        AlreadyUsed,
    }

    /// <summary>Cancels an invite that was not used yet. Cancelling one that is expired or already cancelled is fine and changes nothing.</summary>
    public async Task<CancelOutcome> CancelAsync(Guid id, string? adminName, CancellationToken cancellationToken)
    {
        var row = await db.Invites.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken);
        if (row is null)
        {
            return CancelOutcome.NotFound;
        }

        if (row.UsedAtUtc is not null)
        {
            return CancelOutcome.AlreadyUsed;
        }

        var now = time.GetUtcNow().UtcDateTime;
        var cancelled = await db.Invites
            .Where(i => i.Id == id && i.UsedAtUtc == null && i.CancelledAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CancelledAtUtc, now), cancellationToken);
        if (cancelled > 0)
        {
            logger.LogInformation("Admin '{AdminName}' cancelled invite {InviteId}", adminName, id);
            return CancelOutcome.Done;
        }

        // Somebody used it a moment ago, or it was cancelled a moment ago: look again.
        var latest = await db.Invites.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken);
        return latest?.UsedAtUtc is not null ? CancelOutcome.AlreadyUsed : CancelOutcome.Done;
    }

    /// <summary>Asks "is this invite still good?" and changes nothing at all.</summary>
    public async Task<InvitePeekResult> PeekAsync(string? code, CancellationToken cancellationToken)
    {
        var (row, refusal) = await FindUsableAsync(code, cancellationToken);
        if (row is null)
        {
            return new InvitePeekResult(null, refusal);
        }

        var name = await settings.GetServerNameAsync(cancellationToken) ?? AppVersion.ProductName;
        return new InvitePeekResult(
            new InvitePeekResponse(name, new DateTimeOffset(row.ExpiresAtUtc, TimeSpan.Zero), authOptions.Value.MinPasswordLength),
            InviteRefusal.NotValid);
    }

    /// <summary>
    /// A phone trades an invite for a new member and a login. All in ONE transaction: the invite is used up, the member and
    /// the role are made, then the device and its tokens. If anything is wrong with the name or the password, nothing is
    /// saved and the invite can be used again.
    /// </summary>
    public async Task<InviteAcceptResult> AcceptAsync(InviteAcceptRequest request, CancellationToken cancellationToken)
    {
        var (row, refusal) = await FindUsableAsync(request.Code, cancellationToken);
        if (row is null)
        {
            return new InviteAcceptResult(null, refusal, null);
        }

        var now = time.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Use the invite, but only if nobody used, cancelled or outlived it a moment ago. The check and the change are ONE
        // database command, so two phones with the same invite cannot both win (same pattern as pairing codes).
        var claimed = await db.Invites
            .Where(i => i.Id == row.Id && i.UsedAtUtc == null && i.CancelledAtUtc == null && i.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.UsedAtUtc, now), cancellationToken);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            var latest = await db.Invites.AsNoTracking().SingleAsync(i => i.Id == row.Id, cancellationToken);
            var reason = RefusalFor(latest, now) ?? InviteRefusal.NotValid;
            Refuse(reason, $"invite {row.Id} is {reason} (lost the race)");
            return new InviteAcceptResult(null, reason, null);
        }

        // The name rules are read INSIDE the transaction, after the write lock is taken, so two phones with two invites
        // cannot both take names that share a folder.
        var userName = request.UserName.Trim();
        var existing = await db.Users.AsNoTracking().Select(u => u.UserName).ToListAsync(cancellationToken);
        var adminName = await AdminNameAsync(cancellationToken);
        if (MemberNameRules.Check(userName, adminName, existing.OfType<string>()) is { } problem)
        {
            await transaction.RollbackAsync(cancellationToken);
            logger.LogInformation("Invite {InviteId} not used: the chosen name was refused ({Problem})", row.Id, problem);
            return new InviteAcceptResult(null, InviteRefusal.NotValid,
                new Dictionary<string, string[]> { ["userName"] = [MemberNameRules.MessageFor(problem)] });
        }

        var user = new AppUser { Id = Guid.NewGuid(), UserName = userName, CreatedAtUtc = now };
        var created = await users.CreateAsync(user, request.Password);
        if (!created.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);
            var errors = created.Errors
                .GroupBy(e => e.Code.StartsWith("Password", StringComparison.Ordinal) ? "password" : "userName")
                .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
            logger.LogInformation("Invite {InviteId} not used: the account could not be made ({Fields})", row.Id, string.Join(", ", errors.Keys));
            return new InviteAcceptResult(null, InviteRefusal.NotValid, errors);
        }

        var inRole = await users.AddToRoleAsync(user, Roles.User); // always a member, never an admin
        if (!inRole.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not add the new member to the User role: {string.Join(" ", inRole.Errors.Select(e => e.Description))}");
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
        var tokens = tokenIssuer.Issue(user, Roles.User, device.Id);
        await db.SaveChangesAsync(cancellationToken); // the device and its refresh token together
        await db.Invites
            .Where(i => i.Id == row.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.UsedByUserId, user.Id), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Invite {InviteId} used: new member '{UserName}' on device '{DeviceName}' ({DeviceId})",
            row.Id, user.UserName, device.Name, device.Id);
        return new InviteAcceptResult(new PairResponse(tokens, user.UserName ?? ""), InviteRefusal.NotValid, null);
    }

    /// <summary>The text the phone shows (and the server answers) for a refused invite.</summary>
    public static string MessageFor(InviteRefusal refusal) => refusal switch
    {
        InviteRefusal.AlreadyUsed => "This invite was already used.",
        InviteRefusal.Expired => "This invite has expired.",
        InviteRefusal.Cancelled => "This invite was cancelled.",
        _ => "This invite is not valid.",
    };

    /// <summary>The invite for this code if it can still be used; else why not.</summary>
    private async Task<(Invite? Row, InviteRefusal Refusal)> FindUsableAsync(string? code, CancellationToken cancellationToken)
    {
        if (!PairingCodeGenerator.LooksValid(code))
        {
            Refuse(InviteRefusal.NotValid, "the text is not an invite code");
            return (null, InviteRefusal.NotValid);
        }

        var hash = PairingCodeGenerator.Hash(code!);
        var row = await db.Invites.AsNoTracking().SingleOrDefaultAsync(i => i.CodeHash == hash, cancellationToken);
        if (row is null)
        {
            Refuse(InviteRefusal.NotValid, "no such invite");
            return (null, InviteRefusal.NotValid);
        }

        if (RefusalFor(row, time.GetUtcNow().UtcDateTime) is { } refusal)
        {
            Refuse(refusal, $"invite {row.Id} is {refusal}");
            return (null, refusal);
        }

        return (row, InviteRefusal.NotValid);
    }

    /// <summary>The name of the one admin account (every name is compared with it).</summary>
    private async Task<string> AdminNameAsync(CancellationToken cancellationToken)
    {
        var adminRole = await db.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Name == Roles.Admin, cancellationToken);
        if (adminRole is null)
        {
            return "";
        }

        var adminIds = db.UserRoles.Where(r => r.RoleId == adminRole.Id).Select(r => r.UserId);
        var names = await db.Users.AsNoTracking().Where(u => adminIds.Contains(u.Id)).Select(u => u.UserName).ToListAsync(cancellationToken);
        return names.FirstOrDefault() ?? "";
    }

    private static string StateOf(Invite row, DateTime now) =>
        row.UsedAtUtc is not null ? InviteStates.Used
        : row.CancelledAtUtc is not null ? InviteStates.Cancelled
        : row.ExpiresAtUtc <= now ? InviteStates.Expired
        : InviteStates.Waiting;

    /// <summary>Null when the invite can still be used.</summary>
    private static InviteRefusal? RefusalFor(Invite row, DateTime now) =>
        row.UsedAtUtc is not null ? InviteRefusal.AlreadyUsed
        : row.CancelledAtUtc is not null ? InviteRefusal.Cancelled
        : row.ExpiresAtUtc <= now ? InviteRefusal.Expired
        : null;

    private void Refuse(InviteRefusal refusal, string why) =>
        logger.LogWarning("Invite refused ({Refusal}): {Why}", refusal, why); // never the code, only which kind of problem
}
