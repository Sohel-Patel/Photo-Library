namespace PhotoLibrary.Core.Storage;

/// <summary>
/// Where an original photo or video will be stored.
/// </summary>
/// <param name="FullPath">The absolute path on this computer, used to write the file.</param>
/// <param name="RelativePath">
/// The path from the storage root, always with '/' (for example "library/suhel/2026/12/IMG_1.jpg").
/// This is the value saved in the database, so it is the same on Windows and Linux.
/// </param>
public sealed record LibraryFilePath(string FullPath, string RelativePath);
