namespace PhotoLibrary.Core.Thumbnails;

/// <summary>
/// The photo cannot be made into thumbnails: the file is broken, missing, or not a picture the
/// image library understands. Trying again will not help, so the asset is marked as failed.
/// </summary>
/// <remarks>
/// Problems that may go away (disk full, out of memory) do NOT use this exception, so the photo
/// can be tried again later.
/// </remarks>
public sealed class ThumbnailException(string message, Exception? innerException = null)
    : Exception(message, innerException);
