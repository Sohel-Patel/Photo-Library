using System.ComponentModel.DataAnnotations;

namespace PhotoLibrary.Contracts.Admin.Users;

/// <summary>
/// One row of <c>GET /api/v1/admin/users</c> (task 4.6e): account data and numbers only. Never a file name, a path,
/// an asset id or a link: the admin can never see anybody's photos.
/// </summary>
/// <param name="Role"><c>Roles.Admin</c> or <c>Roles.User</c>. The admin's own row has zeros and no actions.</param>
/// <param name="Enabled">False while the admin has the account turned off.</param>
/// <param name="PhotoCount">Photos in the timeline (not in the trash).</param>
/// <param name="VideoCount">Videos in the timeline (not in the trash).</param>
/// <param name="TrashCount">Photos and videos in the trash (also those being deleted forever).</param>
/// <param name="UsedBytes">Size of all originals, the trash included (the same sum the quota counts).</param>
/// <param name="QuotaBytes">The member's storage limit, or null for no limit.</param>
/// <param name="LastSeenUtc">The newest "last seen" of the account's phones and browsers, or null when it never logged in.</param>
/// <param name="PhoneCount">Phones (the phone app) that are still logged in (a refresh token that is not revoked and not over). Browser logins are not counted.</param>
/// <param name="CreatedAtUtc">When the account was made (null for accounts made before version 0.2.0).</param>
/// <param name="CanDelete">True only for a member who has no photo, video or trash item at all.</param>
/// <param name="CannotDeleteReason">The reason in plain words when <paramref name="CanDelete"/> is false.</param>
public sealed record AdminUserItem(
    Guid Id,
    string UserName,
    string Role,
    bool Enabled,
    int PhotoCount,
    int VideoCount,
    int TrashCount,
    long UsedBytes,
    long? QuotaBytes,
    DateTimeOffset? LastSeenUtc,
    int PhoneCount,
    DateTimeOffset? CreatedAtUtc,
    bool CanDelete,
    string? CannotDeleteReason);

/// <summary>Body of <c>PUT /api/v1/admin/users/{id}/quota</c>. Null removes the limit.</summary>
public sealed class SetQuotaRequest
{
    /// <summary>The most this member may store, in bytes (at least 1). Null: no limit.</summary>
    [Range(1, 1L << 50)]
    public long? QuotaBytes { get; init; }
}

/// <summary>Body of <c>POST /api/v1/admin/users/{id}/password</c>: the admin types a new password and tells the member.</summary>
public sealed class ResetPasswordRequest
{
    [Required, MaxLength(128)]
    public string NewPassword { get; init; } = "";
}

/// <summary>Answer of <c>POST /api/v1/admin/users/{id}/sign-out</c>.</summary>
public sealed record SignOutResponse(int PhonesSignedOut);

/// <summary>
/// Answer of <c>GET /api/v1/admin/overview</c>: numbers for the line at the top of the users page.
/// </summary>
/// <param name="DiskFreeBytes">Free space on the disk that holds the library.</param>
/// <param name="TotalUsedBytes">Size of all originals of all members, the trash included.</param>
/// <param name="ServerLimitGb">The server's storage limit in GB, or null for none.</param>
/// <param name="MinFreeSpaceGb">The server stops taking uploads when less than this is free.</param>
/// <param name="Warnings">Things the admin must know now, in plain words (task 5.4b: encrypted connections are off, or the server has a new key).</param>
/// <param name="AccountCount">All accounts, the admin included.</param>
/// <param name="NewKeyWarning">The one of <paramref name="Warnings"/> that the admin can close (the server has a new key), or null (task 5.4g).</param>
public sealed record AdminOverviewResponse(
    long DiskFreeBytes,
    long TotalUsedBytes,
    int? ServerLimitGb,
    int MinFreeSpaceGb,
    int AccountCount,
    IReadOnlyList<string>? Warnings = null,
    string? NewKeyWarning = null);
