using tusdotnet.Stores;

namespace PhotoLibrary.Server.Uploads;

/// <summary>
/// Opens tusdotnet's disk store for uploads/tmp with our upload ids. The one place that builds it,
/// so the upload endpoint and the clean-up always use the same settings.
/// </summary>
public static class UploadStore
{
    /// <param name="uploadsTmpFolder">StorageLayout.UploadsTmp.</param>
    /// <param name="ownerId">The logged-in user, who can create uploads. Null when no user is logged in
    /// (the clean-up): then the store can still read and delete uploads, but not create them.</param>
    public static TusDiskStore Open(string uploadsTmpFolder, Guid? ownerId) =>
        new(
            uploadsTmpFolder,
            deletePartialFilesOnConcat: true,
            TusDiskBufferSize.Default,
            new UploadFileIdProvider(ownerId));
}
