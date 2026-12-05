namespace PhotoLibrary.Core.Storage;

/// <summary>The storage root cannot be prepared (folder cannot be created, or is not writable).</summary>
public sealed class StorageInitializationException(string message, Exception innerException)
    : Exception(message, innerException);
