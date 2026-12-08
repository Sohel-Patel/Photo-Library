namespace PhotoLibrary.Contracts.Server;

/// <summary>
/// Answer of <c>GET /api/v1/server/status</c> (login needed, any user): what THIS user may upload now.
/// Nothing about other users, no paths and no server-wide totals: only "room for you".
/// </summary>
/// <param name="RoomBytes">
/// How much more this user can upload now: the smallest of the free disk space (minus MinFreeSpaceGb), the room
/// under the server's storage limit and the room under the user's quota. Never below 0. Photos in the trash still count
/// as used until they are deleted for good.
/// </param>
/// <param name="LimitedBy">Which of the three is the smallest: "Disk", "ServerLimit" or "YourQuota".</param>
/// <param name="UploadsAccepted">False when not even a 1-byte file would be accepted now. <c>Reason</c> says why.</param>
/// <param name="Reason">
/// Null while uploads are accepted. Otherwise the same words the server gives when it refuses an upload,
/// for example "The server's disk is almost full: 5.1 GB free, and 5 GB must stay free."
/// </param>
/// <param name="UserUsedBytes">What this user stores now (trash included).</param>
/// <param name="UserQuotaBytes">This user's limit in bytes. Null means no limit for this user.</param>
/// <param name="MaxUploadSizeBytes">The largest single file the server accepts (MaxUploadSizeMb).</param>
/// <param name="MaxHashesPerCheck">The most hashes one <c>assets/check</c> call may hold.</param>
/// <param name="AcceptedMimeTypes">The file types the server keeps, for example "image/jpeg" and "video/mp4".</param>
public sealed record ServerStatusResponse(
    long RoomBytes,
    string LimitedBy,
    bool UploadsAccepted,
    string? Reason,
    long UserUsedBytes,
    long? UserQuotaBytes,
    long MaxUploadSizeBytes,
    int MaxHashesPerCheck,
    IReadOnlyList<string> AcceptedMimeTypes);
