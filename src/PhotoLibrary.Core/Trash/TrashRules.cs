namespace PhotoLibrary.Core.Trash;

/// <summary>
/// The date rules of the trash: when an item in the trash is deleted forever, and how many days it has left.
/// Plain date sums, so they are easy to test.
/// </summary>
public static class TrashRules
{
    /// <summary>The moment an item moved to the trash at <paramref name="deletedAtUtc"/> is deleted forever.</summary>
    public static DateTime DueAtUtc(DateTime deletedAtUtc, int trashDays) => deletedAtUtc.AddDays(trashDays);

    /// <summary>
    /// Items moved to the trash at this moment or earlier are due now. The purge asks the database for
    /// "DeletedAtUtc &lt;= this", so it compares only one date per row.
    /// </summary>
    public static DateTime DueIfDeletedBeforeUtc(DateTime nowUtc, int trashDays) => nowUtc.AddDays(-trashDays);

    /// <summary>True if the item has been in the trash for <paramref name="trashDays"/> days or more.</summary>
    public static bool IsDue(DateTime deletedAtUtc, DateTime nowUtc, int trashDays) =>
        nowUtc >= DueAtUtc(deletedAtUtc, trashDays);

    /// <summary>
    /// Whole days left before the item is deleted forever. 0 means "less than one day" (and also "due").
    /// Rounded down: an item moved to the trash a minute ago has 29 full days and some hours left, so it shows 29.
    /// </summary>
    public static int DaysLeft(DateTime deletedAtUtc, DateTime nowUtc, int trashDays)
    {
        var left = DueAtUtc(deletedAtUtc, trashDays) - nowUtc;
        return left <= TimeSpan.Zero ? 0 : (int)Math.Floor(left.TotalDays);
    }
}
