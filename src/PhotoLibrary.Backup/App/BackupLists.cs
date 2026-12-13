using System.Globalization;

using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.App;

/// <summary>One line of a list page of the Backup tab ("Deleted on the server", "Not accepted", "Too big").</summary>
/// <param name="ItemId">The phone's id of the item (the key of the buttons).</param>
/// <param name="Name">The file name.</param>
/// <param name="Detail">"5 Dec 2025 · 3.2 MB" (the date taken, else the modified date; the parts that are known).</param>
/// <param name="Explain">Why the item is on this list, in words. Null when the list's own introduction says it all.</param>
/// <param name="Sha256">The fingerprint (needed by "Back up again"); null when the file was never fingerprinted.</param>
/// <param name="CanTryAgain">The row has its own "Try again" button (a refusal by the server, not a type it does not keep).</param>
/// <param name="CanBackUpAgain">The row has its own "Back up again" button.</param>
public sealed record BackupListRow(string ItemId, string Name, string Detail, string? Explain, string? Sha256, bool CanTryAgain, bool CanBackUpAgain);

/// <summary>
/// The list pages of the Backup tab (task 3.8d): which address belongs to which list, every word, and how one phone item becomes one row.
/// No thumbnails in 3.8 (owner answer 8): a name, a date, a size. Plain C#, so every rule is tested on the PC.
/// </summary>
public static class BackupLists
{
    /// <summary>How many rows a list page draws before "Show more" (a library can hold thousands of items).</summary>
    public const int PageSize = 100;

    /// <summary>The address below the app's address for a list: <c>backup/deleted</c>.</summary>
    public static string Route(BackupListKind kind) => kind switch
    {
        BackupListKind.DeletedOnServer => "backup/deleted",
        BackupListKind.NotAccepted => "backup/not-accepted",
        BackupListKind.TooBig => "backup/too-big",
        _ => "backup",
    };

    /// <summary>The list for the last part of an address (<c>deleted</c>); <see cref="BackupListKind.None"/> when there is no such list.</summary>
    public static BackupListKind KindFor(string? routePart) => routePart?.ToLowerInvariant() switch
    {
        "deleted" => BackupListKind.DeletedOnServer,
        "not-accepted" => BackupListKind.NotAccepted,
        "too-big" => BackupListKind.TooBig,
        _ => BackupListKind.None,
    };

    /// <summary>The state of the phone's list that a list page shows.</summary>
    public static BackupItemState StateOf(BackupListKind kind) => kind switch
    {
        BackupListKind.DeletedOnServer => BackupItemState.DeletedOnServer,
        BackupListKind.NotAccepted => BackupItemState.NotAccepted,
        BackupListKind.TooBig => BackupItemState.TooBig,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "This count has no list page."),
    };

    // ---------------------------------------------------------------- the words of the pages

    public static string Title(BackupListKind kind) => kind switch
    {
        BackupListKind.DeletedOnServer => BackupTexts.CountDeletedOnServer,
        BackupListKind.NotAccepted => BackupTexts.CountNotAccepted,
        _ => BackupTexts.CountTooBig,
    };

    public static string Intro(BackupListKind kind) => kind switch
    {
        BackupListKind.DeletedOnServer =>
            "You deleted these photos and videos forever on your server, so backup does not send them again. " +
            "If you want one back on the server, choose \"Back up again\".",
        BackupListKind.NotAccepted =>
            "Your server did not keep these files. A kind of file the server does not know stays here. " +
            "A file the server refused can be tried again.",
        _ => "These files are bigger than your server accepts, so they are not sent.",
    };

    public static string Empty(BackupListKind kind) => kind switch
    {
        BackupListKind.DeletedOnServer => "Nothing here. No photo of this phone was deleted forever on the server.",
        BackupListKind.NotAccepted => "Nothing here. The server accepted every file it was sent.",
        _ => "Nothing here. No file is bigger than the server accepts.",
    };

    public const string BackUpAgainButton = "Back up again";
    public const string BackUpAllAgainButton = "Back up all again";
    public const string TryAgainButton = "Try again";
    public const string TryAllAgainButton = "Try all again";
    public const string BackToBackup = "Back to Backup";
    public const string CouldNotRead = "The list could not be read. Try again in a moment.";

    public static string ShowMore(int left) => string.Create(CultureInfo.InvariantCulture, $"Show {Math.Min(left, PageSize):N0} more ({left:N0} left)");

    public static string BackUpAgainTitle(int count) => count == 1 ? "Back up this item again?" : "Back up these items again?";

    // ---------------------------------------------------------------- one row

    /// <param name="item">The phone's list row.</param>
    /// <param name="maxUploadBytes">The largest file the server accepts (<c>server/status</c>), or null when not known now.</param>
    public static BackupListRow Row(BackupItemInfo item, long? maxUploadBytes, TimeProvider time, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(culture);

        var refused = item.State == BackupItemState.NotAccepted && item.NotAcceptedReason == NotAcceptedReason.Refused;
        return new BackupListRow(
            item.ItemId,
            item.FileName,
            Detail(item, time, culture, maxUploadBytes),
            Explain(item, maxUploadBytes),
            item.Sha256,
            CanTryAgain: refused,
            CanBackUpAgain: item.State == BackupItemState.DeletedOnServer && item.Sha256 is not null);
    }

    /// <summary>"5 Dec 2025 · 3.2 MB".</summary>
    public static string Detail(BackupItemInfo item, TimeProvider time, CultureInfo culture, long? maxUploadBytes = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(time);
        var parts = new List<string>();
        if (item.UploadDateMs > 0)
        {
            var moment = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(item.UploadDateMs), time.LocalTimeZone);
            parts.Add(moment.ToString("d MMM yyyy", culture));
        }

        // A too big file next to the limit: never "4 GB" beside "4 GB" when the two differ (exact MB then).
        parts.Add(item.State == BackupItemState.TooBig && maxUploadBytes is { } max
            ? BackupTexts.SizeNextTo(item.SizeBytes, max)
            : BackupTexts.Size(item.SizeBytes));
        return string.Join(" · ", parts);
    }

    /// <summary>Why this item is on its list; null when the page's introduction says it.</summary>
    public static string? Explain(BackupItemInfo item, long? maxUploadBytes)
    {
        ArgumentNullException.ThrowIfNull(item);
        switch (item.State)
        {
            case BackupItemState.TooBig:
                return maxUploadBytes is { } max
                    ? $"Your server accepts files up to {BackupTexts.SizeNextTo(max, item.SizeBytes)}."
                    : "Bigger than your server accepts.";
            case BackupItemState.NotAccepted when item.NotAcceptedReason == NotAcceptedReason.Type:
                return string.IsNullOrWhiteSpace(item.MimeType)
                    ? "Your server does not keep this kind of file."
                    : $"Your server does not keep this kind of file ({item.MimeType}).";
            case BackupItemState.NotAccepted:
                var why = string.IsNullOrWhiteSpace(item.LastProblem) ? "" : $" {item.LastProblem.Trim().TrimEnd('.')}.";
                return $"Your server refused this file {item.Tries} times.{why}";
            default:
                return null;
        }
    }
}
