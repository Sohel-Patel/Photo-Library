namespace PhotoLibrary.Core.Uploads;

/// <summary>Which limit is the smallest one right now.</summary>
public enum UploadLimitKind
{
    /// <summary>The free space on the server's disk (minus the space that must stay free).</summary>
    Disk,

    /// <summary>The server's storage limit (MaxStorageGb).</summary>
    ServerLimit,

    /// <summary>This user's own quota.</summary>
    YourQuota,
}

/// <summary>How many more bytes one user can upload right now, and which limit is the one that stops it.</summary>
/// <param name="Bytes">Never below 0.</param>
/// <param name="LimitedBy">The smallest of the limits. When two are equal: quota, then server limit, then disk (the order <see cref="UploadLimits.IsAllowed"/> checks them).</param>
public sealed record UploadRoom(long Bytes, UploadLimitKind LimitedBy);
