using System.Globalization;

namespace PhotoLibrary.UI.Trash;

/// <summary>The sentences of the Trash screens that depend on a number, in plain C# so they can be tested.</summary>
public static class TrashTexts
{
    /// <summary>"12 days left", "1 day left" or "Less than 1 day left" (the server sends 0 for the last day).</summary>
    public static string DaysLeft(int days) => days switch
    {
        <= 0 => "Less than 1 day left",
        1 => "1 day left",
        _ => string.Create(CultureInfo.InvariantCulture, $"{days} days left"),
    };

    /// <summary>"1 item" or "5 items".</summary>
    public static string ItemCount(int count) =>
        count == 1 ? "1 item" : string.Create(CultureInfo.InvariantCulture, $"{count} items");

    /// <summary>The line under the heading, for example "Items are deleted forever 30 days after you move them here."</summary>
    public static string Explanation(int trashDays) => trashDays switch
    {
        <= 0 => "Items are deleted forever some time after you move them here.",
        1 => "Items are deleted forever 1 day after you move them here.",
        _ => string.Create(CultureInfo.InvariantCulture, $"Items are deleted forever {trashDays} days after you move them here."),
    };

    /// <summary>The question of "Empty trash": "5 items will be deleted forever. They will not be backed up again from your phone. This cannot be undone."</summary>
    public static string EmptyQuestion(int count) =>
        count == 1
            ? "1 item will be deleted forever. It will not be backed up again from your phone. This cannot be undone."
            : string.Create(CultureInfo.InvariantCulture, $"{count} items will be deleted forever. They will not be backed up again from your phone. This cannot be undone.");
}
