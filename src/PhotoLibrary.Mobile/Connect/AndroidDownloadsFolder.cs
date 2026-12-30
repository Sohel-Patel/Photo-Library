using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using Android.Webkit;
using PhotoLibrary.UI.Connect;
using AndroidUri = Android.Net.Uri;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Puts files into the phone's Downloads folder (task 5.4f) with Android's own list of files (<c>MediaStore.Downloads</c>): from Android 10 on that needs
/// no permission, and an app can only write files it made itself. A new file is "pending": no other app sees it before it is complete.
/// The name is already cleaned (<see cref="DownloadFileName"/>). When the name is taken, Android itself adds a number: "photo (1).jpg".
/// </summary>
public sealed class AndroidDownloadsFolder : IDownloadsFolder
{
    private readonly Lazy<Task> _cleanUp = new(() => Task.Run(RemoveHalfFiles));

    private static Context App => Android.App.Application.Context;

    private static ContentResolver Resolver => App.ContentResolver!;

    private static AndroidUri Collection =>
        MediaStore.Downloads.GetContentUri(MediaStore.VolumeExternalPrimary) ?? throw new IOException("Android has no Downloads folder.");

    public long? FreeBytes
    {
        get
        {
            // The app's own folder on the shared storage is on the same disk as Downloads.
            if (App.GetExternalFilesDir(null)?.AbsolutePath is not { } folder)
            {
                return null;
            }

            using var disk = new StatFs(folder);
            return disk.AvailableBytes;
        }
    }

    /// <summary>Removes the half files of an app that was killed in the middle of a download. Runs once per app start.</summary>
    public Task CleanUpAsync() => _cleanUp.Value;

    public async Task<IDownloadFile> CreateAsync(string fileName, CancellationToken cancellationToken)
    {
        await CleanUpAsync(); // first: it must never meet a file of now

        var dot = fileName.LastIndexOf('.');
        using var values = new ContentValues();
        values.Put("_display_name", fileName);
        // The type that belongs to the end of the name: with another one Android would add a second end ("photo.heic.jpg").
        values.Put("mime_type", (dot < 0 ? null : MimeTypeMap.Singleton!.GetMimeTypeFromExtension(fileName[(dot + 1)..].ToLowerInvariant())) ?? "application/octet-stream");
        values.Put("is_pending", 1);
        var uri = Resolver.Insert(Collection, values) ?? throw new IOException("Android did not make the file.");
        try
        {
            return new PendingFile(uri, fileName, Resolver.OpenOutputStream(uri, "w") ?? throw new IOException("Android did not open the file."));
        }
        catch
        {
            Resolver.Delete(uri, null, null);
            throw;
        }
    }

    private static void RemoveHalfFiles()
    {
        try
        {
            const string mine = "is_pending = 1 AND owner_package_name = ?";
            string[] package = [App.PackageName!];
            var ids = new List<long>();
            using (var cursor = QueryWithPending(mine, package))
            {
                while (cursor?.MoveToNext() == true)
                {
                    ids.Add(cursor.GetLong(0));
                }
            }

            foreach (var id in ids)
            {
                Resolver.Delete(ContentUris.WithAppendedId(Collection, id), null, null);
            }
        }
        catch (Java.Lang.Exception exception)
        {
            Android.Util.Log.Warn("PhotoLibrary", "Half downloads could not be removed: " + exception.Message); // Android removes them after a week
        }
    }

    private static Android.Database.ICursor? QueryWithPending(string selection, string[] arguments)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            using var query = new Bundle();
            query.PutString(ContentResolver.QueryArgSqlSelection, selection);
            query.PutStringArray(ContentResolver.QueryArgSqlSelectionArgs, arguments);
            query.PutInt(MediaStore.QueryArgMatchPending, (int)MediaStoreMatchBehavior.Include);
            return Resolver.Query(Collection, ["_id"], query, null);
        }

#pragma warning disable CS0618, CA1422 // Android 10 has no other way to see files that are still being written
        return Resolver.Query(MediaStore.SetIncludePending(Collection), ["_id"], selection, arguments, null);
#pragma warning restore CS0618, CA1422
    }

    /// <summary>
    /// An app from before task 5.4f gave its downloads to Android's download service, which goes on by itself over plain HTTP, also after an update of the
    /// app. What is not finished is cancelled at the app start, before the app can move to the encrypted address. This is the only use of that service.
    /// </summary>
    public static void CancelOldDownloads()
    {
        try
        {
            if (App.GetSystemService(Context.DownloadService) is not DownloadManager manager)
            {
                return;
            }

            using var query = new DownloadManager.Query();
            query.SetFilterByStatus(DownloadStatus.Pending | DownloadStatus.Paused | DownloadStatus.Running);
            using var cursor = manager.InvokeQuery(query); // only the downloads of this app
            var ids = new List<long>();
            while (cursor?.MoveToNext() == true)
            {
                ids.Add(cursor.GetLong(cursor.GetColumnIndexOrThrow("_id")));
            }

            if (ids.Count > 0)
            {
                manager.Remove([.. ids]);
            }
        }
        catch (Java.Lang.Exception exception)
        {
            Android.Util.Log.Warn("PhotoLibrary", "Old downloads could not be cancelled: " + exception.Message);
        }
    }

    private sealed class PendingFile(AndroidUri uri, string fileName, Stream content) : IDownloadFile
    {
        private bool _finished;

        public Stream Content => content;

        public async Task<string> FinishAsync()
        {
            await content.FlushAsync();
            await content.DisposeAsync(); // before the file is shown: a write error can come here

            using var values = new ContentValues();
            values.Put("is_pending", 0);
            if (Resolver.Update(uri, values, null, null) != 1)
            {
                throw new IOException("Android did not finish the file.");
            }

            _finished = true;
            using var cursor = Resolver.Query(uri, ["_display_name"], null, null, null);
            return cursor?.MoveToFirst() == true ? cursor.GetString(0) ?? fileName : fileName;
        }

        public async ValueTask DisposeAsync()
        {
            if (_finished)
            {
                return;
            }

            try
            {
                await content.DisposeAsync();
            }
            catch (Exception exception)
            {
                Android.Util.Log.Warn("PhotoLibrary", "Closing a half download: " + exception.Message);
            }

            try
            {
                Resolver.Delete(uri, null, null);
            }
            catch (Java.Lang.Exception exception)
            {
                Android.Util.Log.Warn("PhotoLibrary", "Removing a half download: " + exception.Message); // the next app start tries again
            }
        }
    }
}
