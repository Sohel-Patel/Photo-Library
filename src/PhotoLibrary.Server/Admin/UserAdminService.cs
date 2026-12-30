using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoLibrary.Contracts.Admin.Users;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Settings;
using PhotoLibrary.Server.Uploads;

namespace PhotoLibrary.Server.Admin;

/// <summary>The answer of a change the admin asked for on one account.</summary>
public enum UserAdminOutcome
{
    Done,

    /// <summary>No such account, or it is the admin's own (the admin is never changed from the users page).</summary>
    NotAMember,

    /// <summary>The new password was not accepted (the words are in the result).</summary>
    PasswordRefused,

    /// <summary>The member still has photos, videos or trash items: it can only be turned off.</summary>
    DeleteBlocked,
}

/// <summary>The result of <see cref="UserAdminService.ResetPasswordAsync"/> and <see cref="UserAdminService.DeleteAsync"/>.</summary>
public sealed record UserAdminResult(UserAdminOutcome Outcome, string? Message = null, IDictionary<string, string[]>? FieldErrors = null);

/// <summary>
/// The admin's users page (task 4.6e): the list with counts, quota, reset password, delete, and the numbers at the top.
/// Turning an account off or on and "sign out of all phones" are done by <see cref="AccountStateService"/> (4.6d), which the
/// endpoints call directly. Everything here shows numbers and account data only: it never reads a file name, a path or a
/// photo, and every change is written to the log with the admin's name, the member's name and never a password.
/// </summary>
public sealed class UserAdminService(
    PhotoLibraryDbContext db,
    UserManager<AppUser> users,
    AccountGate gate,
    AccountStateService accountState,
    StorageLayout layout,
    IDiskSpace diskSpace,
    ServerSettingsService serverSettings,
    AdminWarnings warnings,
    IOptions<PhotoLibraryOptions> options,
    TimeProvider time,
    ILogger<UserAdminService> logger)
{
    public async Task<IReadOnlyList<AdminUserItem>> ListAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;

        var accounts = await db.Users.AsNoTracking()
            .Select(u => new { u.Id, u.UserName, u.QuotaBytes, u.DisabledAtUtc, u.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        var adminIds = (await (from ur in db.UserRoles
                               join r in db.Roles on ur.RoleId equals r.Id
                               where r.Name == Roles.Admin
                               select ur.UserId).ToListAsync(cancellationToken)).ToHashSet();

        var perOwner = await db.Assets
            .GroupBy(a => new { a.OwnerId, a.Type, InTrash = a.DeletedAtUtc != null })
            .Select(g => new { g.Key.OwnerId, g.Key.Type, g.Key.InTrash, Count = g.Count(), Bytes = g.Sum(a => a.SizeBytes) })
            .ToListAsync(cancellationToken);

        var lastSeen = await db.Devices
            .Where(d => d.LastSeenUtc != null)
            .GroupBy(d => d.UserId)
            .Select(g => new { UserId = g.Key, Newest = g.Max(d => d.LastSeenUtc) })
            .ToListAsync(cancellationToken);

        // A phone counts while it has a login that is not revoked and not over (one device can have several rows: count the device once).
        // Browser logins (named "Web: ..." by the web app) are not phones and are not counted (gate 4.6j).
        var phones = await db.RefreshTokens
            .Where(t => t.RevokedUtc == null && t.ExpiresUtc > now)
            .Join(db.Devices.Where(d => !d.Name.StartsWith(DeviceKinds.WebPrefix) && d.Name != DeviceKinds.WebUnknown), t => t.DeviceId, d => d.Id, (t, d) => new { d.UserId, d.Id })
            .Distinct()
            .GroupBy(x => x.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var items = new List<AdminUserItem>(accounts.Count);
        foreach (var account in accounts)
        {
            var isAdmin = adminIds.Contains(account.Id);
            var mine = isAdmin ? [] : perOwner.Where(a => a.OwnerId == account.Id).ToList(); // the admin's own row has zeros
            var photos = mine.Where(a => !a.InTrash && a.Type == AssetType.Photo).Sum(a => a.Count);
            var videos = mine.Where(a => !a.InTrash && a.Type == AssetType.Video).Sum(a => a.Count);
            var trash = mine.Where(a => a.InTrash).Sum(a => a.Count);
            var newest = lastSeen.FirstOrDefault(l => l.UserId == account.Id)?.Newest;

            items.Add(new AdminUserItem(
                account.Id,
                account.UserName ?? "",
                isAdmin ? Roles.Admin : Roles.User,
                Enabled: account.DisabledAtUtc is null,
                photos,
                videos,
                trash,
                UsedBytes: mine.Sum(a => a.Bytes),
                QuotaBytes: isAdmin ? null : account.QuotaBytes,
                LastSeenUtc: newest is { } seen ? new DateTimeOffset(DateTime.SpecifyKind(seen, DateTimeKind.Utc)) : null,
                PhoneCount: phones.FirstOrDefault(p => p.UserId == account.Id)?.Count ?? 0,
                CreatedAtUtc: account.CreatedAtUtc is { } created ? new DateTimeOffset(DateTime.SpecifyKind(created, DateTimeKind.Utc)) : null,
                CanDelete: !isAdmin && photos + videos + trash == 0,
                CannotDeleteReason: isAdmin ? "The admin account cannot be deleted."
                    : photos + videos + trash == 0 ? null : DeleteBlockedText(photos + videos + trash, trash)));
        }

        // The admin first, then the members by name.
        return [.. items.OrderBy(i => i.Role == Roles.Admin ? 0 : 1).ThenBy(i => i.UserName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The numbers of the line at the top of the users page.</summary>
    public async Task<AdminOverviewResponse> OverviewAsync(CancellationToken cancellationToken)
    {
        var used = await db.Assets.SumAsync(a => a.SizeBytes, cancellationToken);
        return new AdminOverviewResponse(
            DiskFreeBytes: diskSpace.GetFreeBytes(layout.Root),
            TotalUsedBytes: used,
            ServerLimitGb: await serverSettings.GetEffectiveMaxStorageGbAsync(cancellationToken),
            MinFreeSpaceGb: options.Value.MinFreeSpaceGb,
            AccountCount: await db.Users.CountAsync(cancellationToken),
            Warnings: warnings.Read(),
            NewKeyWarning: warnings.NewKeyWarning);
    }

    /// <summary>
    /// Sets the member's storage limit, or removes it (null). A limit below what the member already uses is allowed: nothing is deleted,
    /// new uploads stop with the usual quota message.
    /// </summary>
    public async Task<UserAdminOutcome> SetQuotaAsync(Guid userId, long? quotaBytes, string? byAdmin, CancellationToken cancellationToken)
    {
        if (await gate.RefreshAsync(userId, cancellationToken) is not { Role: Roles.User })
        {
            return UserAdminOutcome.NotAMember;
        }

        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        user.QuotaBytes = quotaBytes;
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Admin '{AdminName}' set the storage limit of '{UserName}' to {Quota}",
            byAdmin, user.UserName, quotaBytes is { } bytes ? $"{bytes} bytes" : "no limit");
        return UserAdminOutcome.Done;
    }

    /// <summary>
    /// Sets a new password for a member (the admin tells the member), clears a wrong-password lockout and signs the member out of
    /// all phones. The old password stops working at once.
    /// </summary>
    public async Task<UserAdminResult> ResetPasswordAsync(Guid userId, string newPassword, string? byAdmin, CancellationToken cancellationToken)
    {
        if (await gate.RefreshAsync(userId, cancellationToken) is not { Role: Roles.User })
        {
            return new UserAdminResult(UserAdminOutcome.NotAMember);
        }

        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return new UserAdminResult(UserAdminOutcome.NotAMember);
        }

        // The server has no e-mail and no reset token provider, so the password is replaced directly. The new password is judged FIRST
        // by the same rules as a new account (length), so a refused password never leaves the account without one.
        var problems = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var judged = await validator.ValidateAsync(users, user, newPassword);
            problems.AddRange(judged.Errors.Select(e => e.Description));
        }

        if (problems.Count > 0)
        {
            logger.LogInformation("Admin '{AdminName}' tried to reset the password of '{UserName}', but the new password was not accepted", byAdmin, user.UserName);
            return new UserAdminResult(
                UserAdminOutcome.PasswordRefused,
                FieldErrors: new Dictionary<string, string[]> { ["newPassword"] = [.. problems] });
        }

        var removed = await users.RemovePasswordAsync(user);
        var added = removed.Succeeded ? await users.AddPasswordAsync(user, newPassword) : removed;
        if (!added.Succeeded)
        {
            throw new InvalidOperationException("The password could not be set: " + string.Join(" ", added.Errors.Select(e => e.Description)));
        }

        await users.ResetAccessFailedCountAsync(user);
        await users.SetLockoutEndDateAsync(user, null);
        await accountState.SignOutAllAsync(userId, byAdmin, cancellationToken);

        logger.LogInformation("Admin '{AdminName}' reset the password of '{UserName}'", byAdmin, user.UserName);
        return new UserAdminResult(UserAdminOutcome.Done);
    }

    /// <summary>
    /// Deletes a member, but ONLY when the member has no asset row at all (timeline, trash, or a delete-forever that is not finished).
    /// Then the account, its phones, logins, pairing codes, remembered deleted-forever fingerprints and unfinished uploads go, and its
    /// library folder if it holds no file. A folder with any file in it is left alone (and written to the log).
    /// </summary>
    public async Task<UserAdminResult> DeleteAsync(Guid userId, string? byAdmin, CancellationToken cancellationToken)
    {
        if (await gate.RefreshAsync(userId, cancellationToken) is not { Role: Roles.User })
        {
            return new UserAdminResult(UserAdminOutcome.NotAMember);
        }

        var total = await db.Assets.CountAsync(a => a.OwnerId == userId, cancellationToken);
        if (total > 0)
        {
            var inTrash = await db.Assets.CountAsync(a => a.OwnerId == userId && a.DeletedAtUtc != null, cancellationToken);
            logger.LogInformation("Admin '{AdminName}' tried to delete an account that still has {Total} items: refused", byAdmin, total);
            return new UserAdminResult(UserAdminOutcome.DeleteBlocked, DeleteBlockedText(total, inTrash));
        }

        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return new UserAdminResult(UserAdminOutcome.NotAMember);
        }

        var userName = user.UserName ?? "";

        // Rows first (one transaction), then files: a crash in between leaves only a few unneeded files, never a half-made account.
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var deviceIds = db.Devices.Where(d => d.UserId == userId).Select(d => d.Id);
            await db.RefreshTokens.Where(t => deviceIds.Contains(t.DeviceId)).ExecuteDeleteAsync(cancellationToken);
            await db.Devices.Where(d => d.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            await db.PairingCodes.Where(c => c.UserId == userId).ExecuteDeleteAsync(cancellationToken);
            await db.DeletedFingerprints.Where(f => f.OwnerId == userId).ExecuteDeleteAsync(cancellationToken);
            await db.Invites.Where(i => i.UsedByUserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.UsedByUserId, (Guid?)null), cancellationToken);

            var deleted = await users.DeleteAsync(user); // also its roles and claims
            if (!deleted.Succeeded)
            {
                throw new InvalidOperationException("The account could not be deleted: " + string.Join(" ", deleted.Errors.Select(e => e.Description)));
            }

            await transaction.CommitAsync(cancellationToken);
        }

        await gate.RefreshAsync(userId, cancellationToken); // gone: its tokens and links stop at once
        var removedUploads = DeleteUnfinishedUploads(userId);
        var folderRemoved = DeleteLibraryFolderIfEmpty(userName);

        logger.LogInformation(
            "Admin '{AdminName}' deleted the account '{UserName}' ({Uploads} unfinished uploads removed, library folder {Folder})",
            byAdmin, userName, removedUploads, folderRemoved);
        return new UserAdminResult(UserAdminOutcome.Done);
    }

    /// <summary>"This account still has 5 photos and videos (2 in the trash). Turn it off instead."</summary>
    public static string DeleteBlockedText(int total, int inTrash) =>
        $"This account still has {total} photos and videos ({inTrash} in the trash). Turn it off instead.";

    /// <summary>Upload ids start with the owner's id (<see cref="UploadFileId"/>); every file of such an upload is removed.</summary>
    private int DeleteUnfinishedUploads(Guid ownerId)
    {
        if (!Directory.Exists(layout.UploadsTmp))
        {
            return 0;
        }

        var prefix = ownerId.ToString("N") + "-";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(layout.UploadsTmp))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                File.Delete(file);
                ids.Add(name.Split('.')[0]);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "An unfinished upload file of a deleted account could not be removed");
            }
        }

        return ids.Count;
    }

    /// <summary>Removes the member's library folder, but only when it holds no file at all (empty year / month folders do not count).</summary>
    private string DeleteLibraryFolderIfEmpty(string userName)
    {
        string folder;
        try
        {
            folder = Path.Combine(layout.Library, SafeName.ToFolderName(userName));
        }
        catch (ArgumentException)
        {
            return "not named";
        }

        if (!Directory.Exists(folder))
        {
            return "not there";
        }

        try
        {
            if (Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any())
            {
                logger.LogWarning("The library folder of the deleted account '{UserName}' still holds files and was left alone", userName);
                return "left alone (it holds files)";
            }

            Directory.Delete(folder, recursive: true); // only empty folders are inside
            return "removed";
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "The empty library folder of the deleted account '{UserName}' could not be removed", userName);
            return "left alone (could not be removed)";
        }
    }
}
