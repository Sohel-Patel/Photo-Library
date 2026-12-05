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

    private static string Mb(long bytes) => (bytes / BytesPerMb).ToString("0.#", CultureInfo.InvariantCulture);

    private static string Gb(long bytes) => (bytes / BytesPerGb).ToString("0.#", CultureInfo.InvariantCulture);
}
