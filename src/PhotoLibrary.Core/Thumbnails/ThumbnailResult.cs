namespace PhotoLibrary.Core.Thumbnails;

/// <summary>
/// The size of the ORIGINAL photo as people see it: after turning it upright with the EXIF rotation.
/// A phone photo held upright is often saved as 4000 x 3000 with "rotate 90°"; here it is 3000 x 4000.
/// </summary>
public sealed record ThumbnailResult(int Width, int Height);
