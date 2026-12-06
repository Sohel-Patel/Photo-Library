using System.Globalization;

namespace PhotoLibrary.UI.Setup;

/// <summary>Sizes in plain words for the setup pages.</summary>
public static class ByteFormat
{
    private const double BytesPerGb = 1024.0 * 1024 * 1024;

    /// <summary>"12.3 GB": one decimal, 1 GB = 1024 × 1024 × 1024 bytes (the way Windows shows disk sizes).</summary>
    public static string Gigabytes(long bytes) =>
        string.Create(CultureInfo.InvariantCulture, $"{bytes / BytesPerGb:0.0} GB");

    /// <summary>How many whole GB fit in <paramref name="bytes"/> (the biggest storage limit a disk can hold).</summary>
    public static long WholeGigabytes(long bytes) => (long)(bytes / BytesPerGb);
}
