using PhotoLibrary.Core.Assets;

namespace PhotoLibrary.Data.Entities;

/// <summary>One photo or video in the library. The file itself lives at <see cref="RelativePath"/>.</summary>
public class Asset
{
    /// <summary>The longest <see cref="ThumbError"/> the database keeps. A longer reason is cut.</summary>
    public const int MaxThumbErrorLength = 500;

    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public string Sha256 { get; set; } = "";            // unique per owner: the duplicate check
    public string OriginalFileName { get; set; } = "";
    public string RelativePath { get; set; } = "";      // library/<user>/2026/12/IMG_....jpg
    public AssetType Type { get; set; }
    public string MimeType { get; set; } = "";
    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? DurationSeconds { get; set; }
    public DateTime TakenAtUtc { get; set; }
    public DateTime TakenAtLocal { get; set; }
    public DateSource TakenAtSource { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? CameraModel { get; set; }
    public ThumbStatus ThumbStatus { get; set; }
    public string? ThumbError { get; set; }             // why the thumbnails failed; null unless ThumbStatus is Failed

    /// <summary>
    /// Starts at 0 and goes up by 1 each time the thumbnail job makes this photo's thumbnails.
    /// It is part of the thumbnail links, so a remade thumbnail gets a new link and the browser
    /// does not show the old one from its cache.
    /// </summary>
    public int ThumbVersion { get; set; }
    public bool IsFavorite { get; set; }
    public Guid? SourceDeviceId { get; set; }
    public DateTime UploadedAtUtc { get; set; }
    public DateTime? DeletedAtUtc { get; set; }         // in trash since; deleted forever after TrashDays

    /// <summary>
    /// Set when deleting this item forever has begun (Delete forever, Empty trash, or TrashDays are over).
    /// It is the written "to-do note": it is saved BEFORE the file is deleted, and the row itself is removed
    /// only after its files are gone. A row with this note is hidden from the trash, cannot be restored, and is
    /// finished at the next chance (also after a power cut). Null: not being deleted.
    /// </summary>
    public DateTime? PurgeRequestedAtUtc { get; set; }
}
