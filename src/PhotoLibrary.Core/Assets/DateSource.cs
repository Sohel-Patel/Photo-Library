namespace PhotoLibrary.Core.Assets;

/// <summary>Where an asset's "date taken" came from, best source first.</summary>
public enum DateSource
{
    /// <summary>The date stored in the photo by the camera (EXIF).</summary>
    Exif,

    /// <summary>The file's modified date, used when there is no EXIF date.</summary>
    FileDate,

    /// <summary>The time of the upload, used when nothing better is known.</summary>
    UploadTime,

    /// <summary>
    /// An estimate: the 15th of the month folder the file is in. Only used by the startup check, for a
    /// file without a row and without a date inside, when the file's modified date is not in that month.
    /// </summary>
    FolderMonth,
}
