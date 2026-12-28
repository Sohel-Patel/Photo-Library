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

    /// <summary>"12 items moved to Trash" (the message with Undo, task 5.1).</summary>
    public static string Moved(int count) => ItemCount(count) + " moved to Trash";

    /// <summary>"Move 51 items to trash?"</summary>
    public static string MoveQuestion(int count) => "Move " + ItemCount(count) + " to trash?";

    /// <summary>"12 items are back." or "10 of 12 items are back. 2 could not be restored."</summary>
    public static string BroughtBack(int back, int asked) =>
        back < asked ? string.Create(CultureInfo.InvariantCulture, $"{back} of {ItemCount(asked)} {(back == 1 ? "is" : "are")} back. {asked - back} could not be restored.")
        : back == 1 ? "1 item is back."
        : ItemCount(back) + " are back.";

    /// <summary>"Undo did not work. The items are in the Trash for 30 days."</summary>
    public static string UndoFailed(int count, int trashDays) =>
        "Undo did not work. " + (count == 1 ? "The item is" : "The items are") + " in the Trash" + trashDays switch
        {
            <= 0 => ".",
            1 => " for 1 day.",
            _ => string.Create(CultureInfo.InvariantCulture, $" for {trashDays} days."),
        };

    /// <summary>The question of "Empty trash": "5 items will be deleted forever. They will not be backed up again from your phone. This cannot be undone."</summary>
    public static string EmptyQuestion(int count) =>
        count == 1
            ? "1 item will be deleted forever. It will not be backed up again from your phone. This cannot be undone."
            : string.Create(CultureInfo.InvariantCulture, $"{count} items will be deleted forever. They will not be backed up again from your phone. This cannot be undone.");
}
