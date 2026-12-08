using System.Globalization;

namespace PhotoLibrary.Core.Uploads;

/// <summary>
/// Decides if one upload fits inside all limits: file size, the user's quota, the server's
/// limit and free disk space. This class only does the sums; the caller collects the numbers.
/// </summary>
public static class UploadLimits
{
    private const double BytesPerMb = 1024d * 1024;
    private const double BytesPerGb = 1024d * 1024 * 1024;

    /// <summary>
    /// Returns true if the upload is allowed. If not, <paramref name="reason"/> says why,
    /// in words a user can understand.
    /// </summary>
    public static bool IsAllowed(UploadLimitInput input, out string reason)
    {
        var size = input.FileSizeBytes;

        if (size <= 0)
        {
            reason = "The file is empty.";
            return false;
        }

        if (size > input.MaxFileSizeBytes)
        {
            reason = $"The file is {Mb(size)} MB, but the largest file allowed is {Mb(input.MaxFileSizeBytes)} MB.";
            return false;
        }

        if (input.UserQuotaBytes is { } quota && input.UserUsedBytes + size > quota)
        {
            reason = $"Your storage is full: you use {Gb(input.UserUsedBytes)} GB of your {Gb(quota)} GB.";
            return false;
        }

        if (input.ServerMaxBytes is { } serverMax && input.ServerUsedBytes + size > serverMax)
        {
            reason = $"The server is full: it stores {Gb(input.ServerUsedBytes)} GB of {Gb(serverMax)} GB.";
            return false;
        }

        if (input.FreeDiskBytes - size < input.MinFreeDiskBytes)
        {
            reason = $"The server's disk is almost full: {Gb(input.FreeDiskBytes)} GB free, " +
                     $"and {Gb(input.MinFreeDiskBytes)} GB must stay free.";
            return false;
        }

        reason = "";
        return true;
    }

    /// <summary>
    /// How many more bytes this user can upload now: the smallest of the room left on the disk, under the server's
    /// limit and under the user's quota. It uses the same sums as <see cref="IsAllowed"/>, so a file of exactly
    /// this size fits and one byte more does not (a test checks this). <c>FileSizeBytes</c> and
    /// <c>MaxFileSizeBytes</c> of the input are not used: the largest single file is a separate number.
    /// </summary>
    public static UploadRoom Room(UploadLimitInput input)
    {
        // Start with the disk. The server limit and the quota replace it when they are smaller OR equal,
        // so in a tie the name matches the reason IsAllowed gives (quota, then server, then disk).
        var room = new UploadRoom(input.FreeDiskBytes - input.MinFreeDiskBytes, UploadLimitKind.Disk);

        if (input.ServerMaxBytes is { } serverMax && serverMax - input.ServerUsedBytes <= room.Bytes)
        {
            room = new UploadRoom(serverMax - input.ServerUsedBytes, UploadLimitKind.ServerLimit);
        }

        if (input.UserQuotaBytes is { } quota && quota - input.UserUsedBytes <= room.Bytes)
        {
            room = new UploadRoom(quota - input.UserUsedBytes, UploadLimitKind.YourQuota);
        }

        return room with { Bytes = Math.Max(0, room.Bytes) };
    }

    private static string Mb(long bytes) => (bytes / BytesPerMb).ToString("0.#", CultureInfo.InvariantCulture);

    private static string Gb(long bytes) => (bytes / BytesPerGb).ToString("0.#", CultureInfo.InvariantCulture);
}
