namespace PhotoLibrary.Backup.Scanning;

/// <summary>An upload that was started for a file that has changed or is gone. The engine asks the server to drop it (best effort).</summary>
public sealed record AbandonedUpload(string ItemId, string UploadPath);

/// <summary>What one scan of the phone found, compared with the list.</summary>
public sealed record ScanResult(
    int NewItems,
    int ChangedItems,
    int RenamedItems,
    int UnchangedItems,
    int GoneItems,
    int ReturnedItems,
    IReadOnlySet<string> PendingItemIds,
    IReadOnlyList<AbandonedUpload> AbandonedUploads)
{
    /// <summary>Items the phone says are still being recorded or written: left alone this run (no row made, nothing changed).</summary>
    public int PendingSkipped => PendingItemIds.Count;

    /// <summary>Every item the phone listed (pending ones too).</summary>
    public int ItemsOnPhone => NewItems + ChangedItems + RenamedItems + UnchangedItems + PendingSkipped;
}
