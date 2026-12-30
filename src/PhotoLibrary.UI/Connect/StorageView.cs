using System.Globalization;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// "Your storage" on the phone's Settings tab (task 5.5): what the bar and the lines under it say. Everything comes from
/// <c>server/status</c>. A warning is always said in words too, never by the colour of the bar alone. Numbers are written the
/// same way on every phone (1 GB = 1024 MB).
/// </summary>
/// <param name="BarPercent">How full the bar is, 0 to 100. Null: this person has no limit, so there is no bar.</param>
/// <param name="BarWarning">True from 90 % of the person's limit: the bar gets the warning colour.</param>
/// <param name="Used">"30 GB of 65 GB used", or "30 GB used" without a limit.</param>
/// <param name="Free">"35 GB free": the real room, which can be less than the limit minus the used part. Null without a limit.</param>
/// <param name="NoLimit">"No limit", or null when this person has a limit.</param>
/// <param name="Warning">"Your storage is almost full." or the "full" words, or null.</param>
/// <param name="ServerNote">Said when the server itself has less room than this person's limit leaves, or none at all.</param>
/// <param name="LargestFile">"Largest file: 4,096 MB".</param>
public sealed record StorageView(
    int? BarPercent,
    bool BarWarning,
    string Used,
    string? Free,
    string? NoLimit,
    string? Warning,
    string? ServerNote,
    string LargestFile)
{
    public const string Title = "Your storage";
    public const string NoLimitText = "No limit";
    public const string AlmostFull = "Your storage is almost full.";
    public const string Full = "Your storage is full. New photos can't be backed up.";
    public const string ServerFull = "The server is full. New photos can't be backed up.";
    public const string TrashNote = "Items in the Trash count too.";

    private const double Mb = 1024.0 * 1024;
    private const double Gb = Mb * 1024;

    public static StorageView From(ServerStatusResponse status)
    {
        var used = Math.Max(0, status.UserUsedBytes);
        var room = status.UploadsAccepted ? Math.Max(0, status.RoomBytes) : 0;
        var largest = string.Create(CultureInfo.InvariantCulture, $"Largest file: {status.MaxUploadSizeBytes / Mb:N0} MB");

        if (status.UserQuotaBytes is not { } quota)
        {
            // No limit: only what is used. A server with no room at all is still said, or the person would not know why
            // nothing is backed up.
            return new StorageView(
                BarPercent: null, BarWarning: false, Used: $"{Size(used)} used", Free: null, NoLimit: NoLimitText,
                Warning: null, ServerNote: room == 0 ? ServerFull : null, LargestFile: largest);
        }

        var full = used >= quota;
        var almostFull = !full && (Int128)used * 10 >= (Int128)quota * 9;
        var ownRoom = Math.Max(0, quota - used);

        string? serverNote = null;
        if (!full && room < ownRoom)
        {
            serverNote = room == 0 ? ServerFull : $"The server has only {Size(room)} left for you.";
        }

        return new StorageView(
            BarPercent: full ? 100 : (int)(used * 100.0 / quota),
            BarWarning: full || almostFull,
            Used: $"{Size(used)} of {Size(quota)} used",
            Free: $"{Size(Math.Min(room, ownRoom))} free",
            NoLimit: null,
            Warning: full ? Full : almostFull ? AlmostFull : null,
            ServerNote: serverNote,
            LargestFile: largest);
    }

    // 120 GB, 12.3 GB, 800 MB.
    private static string Size(long bytes) => bytes >= Gb * 10
        ? string.Create(CultureInfo.InvariantCulture, $"{bytes / Gb:N0} GB")
        : bytes >= Gb
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes / Gb:0.#} GB")
            : string.Create(CultureInfo.InvariantCulture, $"{bytes / Mb:N0} MB");
}
