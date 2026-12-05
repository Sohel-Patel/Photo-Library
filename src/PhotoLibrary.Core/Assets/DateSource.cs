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
}
