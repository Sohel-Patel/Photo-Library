namespace PhotoLibrary.Backup.Scanning;

/// <summary>An upload that was started for a file that has changed, is gone, or is now outside the backup choice. The engine asks the server to drop it (best effort).</summary>
public sealed record AbandonedUpload(string ItemId, string UploadPath);

/// <summary>What one scan of the phone found, compared with the list.</summary>
/// <param name="PendingItemIds">Items in the choice that the phone is still writing.</param>
/// <param name="ItemsInChoice">How many listed items the backup choice takes (pending ones too).</param>
/// <param name="ItemsOutsideChoice">How many it does not take (task 5.2: with "Camera only", everything outside the camera folder).</param>
public sealed record ScanResult(
    int NewItems,
    int ChangedItems,
    int RenamedItems,
    int UnchangedItems,
    int GoneItems,
    int ReturnedItems,
    IReadOnlySet<string> PendingItemIds,
    IReadOnlyList<AbandonedUpload> AbandonedUploads,
    int ItemsInChoice,
    int ItemsOutsideChoice)
{
    /// <summary>Items the phone says are still being recorded or written: left alone this run (no row made, nothing changed).</summary>
    public int PendingSkipped => PendingItemIds.Count;

    /// <summary>Every item the phone listed (pending ones too).</summary>
    public int ItemsOnPhone => ItemsInChoice + ItemsOutsideChoice;

    /// <summary>The choice takes nothing, but the phone does have other photos or videos. (A phone with no photos at all is not this.)</summary>
    public bool NothingInChoice => ItemsInChoice == 0 && ItemsOutsideChoice > 0;
}
