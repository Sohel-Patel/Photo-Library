using System.Globalization;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// The words for "is the home server on?". The server is a computer at home that is off most of the time, so "off" is
/// normal: friendly words, no error words. Times use the phone's own short time format (<paramref name="culture"/>) and the
/// phone's time zone (the <see cref="TimeProvider"/>), so the tests can fix both.
/// </summary>
public static class ServerStatusTexts
{
    public const string On = "Server is on";

    public const string Checking = "Checking…";

    /// <summary>The server is off and the app has never seen it on.</summary>
    public const string OffNeverSeen = "Server is off";

    /// <summary>The words for a status. <paramref name="lastSeen"/> is only used while the server is off.</summary>
    public static string For(ServerStatus status, DateTimeOffset? lastSeen, TimeProvider time, CultureInfo culture) => status switch
    {
        ServerStatus.On => On,
        ServerStatus.Off => Off(lastSeen, time, culture),
        _ => Checking,
    };

    /// <summary>"Server is off · last seen 18:42" (or "Server is off" when the app has never seen it on).</summary>
    public static string Off(DateTimeOffset? lastSeen, TimeProvider time, CultureInfo culture) =>
        lastSeen is { } seen ? $"{OffNeverSeen} · last seen {LastSeen(seen, time, culture)}" : OffNeverSeen;

    /// <summary>
    /// When the server was last seen: "18:42" today, "yesterday 18:42", "5 Dec 18:42" for anything older, and
    /// "5 Dec 2025 18:42" when that was in another year. The day is the day on the phone, not at the server. A time in the
    /// future (the phone's clock was changed) counts as today.
    /// </summary>
    public static string LastSeen(DateTimeOffset lastSeen, TimeProvider time, CultureInfo culture)
    {
        var seen = TimeZoneInfo.ConvertTime(lastSeen, time.LocalTimeZone);
        var today = TimeZoneInfo.ConvertTime(time.GetUtcNow(), time.LocalTimeZone).Date;
        var clock = seen.ToString("t", culture);

        if (seen.Date >= today)
        {
            return clock;
        }

        if (seen.Date == today.AddDays(-1))
        {
            return $"yesterday {clock}";
        }

        var date = seen.ToString(seen.Year == today.Year ? "d MMM" : "d MMM yyyy", culture);
        return $"{date} {clock}";
    }

    /// <summary>
    /// The free space line of the Settings page: "120 GB free for your photos · largest file 4,096 MB", or the server's own
    /// reason when it takes no uploads now. Numbers are written the same way on every phone.
    /// </summary>
    public static string Room(ServerStatusResponse status)
    {
        if (!status.UploadsAccepted)
        {
            return string.IsNullOrWhiteSpace(status.Reason) ? "Your server cannot take more photos right now." : status.Reason;
        }

        var largest = string.Create(CultureInfo.InvariantCulture, $"{status.MaxUploadSizeBytes / (1024.0 * 1024):N0} MB");
        return $"{Room(status.RoomBytes)} free for your photos · largest file {largest}";
    }

    // 120 GB, 12.3 GB, 800 MB. 1 GB = 1024 MB, like the rest of the app.
    private static string Room(long bytes)
    {
        const double Mb = 1024.0 * 1024;
        const double Gb = Mb * 1024;
        return bytes >= Gb * 10
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes / Gb:N0} GB")
            : bytes >= Gb
                ? string.Create(CultureInfo.InvariantCulture, $"{bytes / Gb:0.#} GB")
                : string.Create(CultureInfo.InvariantCulture, $"{bytes / Mb:N0} MB");
    }
}
