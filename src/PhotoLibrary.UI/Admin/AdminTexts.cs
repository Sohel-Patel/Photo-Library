using System.Globalization;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Admin;

/// <summary>The words of the admin's pages that depend on a number or a name, in plain C# so they can be tested. Easy English.</summary>
public static class AdminTexts
{
    private const long BytesPerGb = 1024L * 1024 * 1024;

    /// <summary>"12.3 GB", "800 MB", "0 B": the size of a library.</summary>
    public static string Size(long bytes) => bytes switch
    {
        <= 0 => "0 B",
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, bytes / 1024)} KB"),
        < BytesPerGb => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0} MB"),
        _ => ByteFormat.Gigabytes(bytes),
    };

    /// <summary>"No limit", or "10.0 GB".</summary>
    public static string Quota(long? quotaBytes) => quotaBytes is { } bytes ? Size(bytes) : "No limit";

    /// <summary>"Never", "Just now", "5 minutes ago", "3 hours ago", "2 days ago", or the date for older times.</summary>
    public static string LastSeen(DateTimeOffset? seen, DateTimeOffset now)
    {
        if (seen is not { } time)
        {
            return "Never";
        }

        var ago = now - time;
        return ago.TotalMinutes switch
        {
            < 1 => "Just now",
            < 2 => "1 minute ago",
            < 60 => string.Create(CultureInfo.InvariantCulture, $"{(int)ago.TotalMinutes} minutes ago"),
            < 120 => "1 hour ago",
            < 24 * 60 => string.Create(CultureInfo.InvariantCulture, $"{(int)ago.TotalHours} hours ago"),
            < 48 * 60 => "1 day ago",
            < 30 * 24 * 60 => string.Create(CultureInfo.InvariantCulture, $"{(int)ago.TotalDays} days ago"),
            _ => time.UtcDateTime.ToString("d MMM yyyy", CultureInfo.InvariantCulture),
        };
    }

    public static string Phones(int count) =>
        count == 1 ? "1 phone" : string.Create(CultureInfo.InvariantCulture, $"{count} phones");

    /// <summary>"Anna already uses 12.0 GB, more than 10.0 GB." Shown when a quota is lower than what the member stores now.</summary>
    public static string QuotaBelowUsed(string userName, long usedBytes, long quotaBytes) =>
        $"{userName} already uses {Size(usedBytes)}, more than {Size(quotaBytes)}. Nothing is deleted, but new photos cannot be added.";

    public static string TurnOffTitle(string userName) => $"Turn off {userName}?";

    public static string TurnOffMessage(string userName) =>
        $"The phones of {userName} are signed out, and {userName} cannot log in until you turn the account on again. The photos are kept.";

    public static string TurnOnTitle(string userName) => $"Turn on {userName}?";

    public static string TurnOnMessage(string userName) =>
        $"{userName} can log in again with the same password. The phones stay signed out, so each phone logs in once more.";

    public static string SignOutTitle(string userName) => $"Sign {userName} out of all phones?";

    public static string SignOutMessage(string userName) =>
        $"Every phone and browser of {userName} is logged out now. {userName} can log in again with the password.";

    public static string DeleteTitle(string userName) => $"Delete the account of {userName}?";

    public static string DeleteMessage(string userName) =>
        $"The account {userName} is removed for good. The account has no photos or videos. This cannot be undone.";

    /// <summary>After a password reset: the admin must tell the member.</summary>
    public static string PasswordDone(string userName) =>
        $"Tell {userName} the new password. The phones of {userName} are signed out.";

    public static string SignedOut(string userName, int phones) =>
        phones == 0
            ? $"{userName} had no phone logged in. Nothing else changed."
            : $"{userName} is signed out of {Phones(phones)}.";
}
