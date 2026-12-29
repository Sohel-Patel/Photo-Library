using System.Runtime.CompilerServices;
using Android.Content;
using Android.OS;
using Android.Provider;
using Microsoft.Win32.SafeHandles;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Mobile.PhoneAccess;
using AndroidUri = Android.Net.Uri;

namespace PhotoLibrary.Mobile.Media;

/// <summary>
/// The phone's real photo list for the backup engine (task 3.8b): Android's MediaStore, every external volume (the SD card too),
/// photos and videos. The rules that are plain C# (the item id, a row as a <see cref="PhoneItem"/>, the column list) are in
/// <see cref="MediaStoreRules"/> and are tested on the PC; this class only talks to Android.
/// <list type="bullet">
/// <item><b>Pending items are listed on purpose.</b> Android hides items that are still being written (a video being recorded) unless
/// asked: the engine would then think a known item is gone. The engine skips them (<see cref="PhoneItem.IsPending"/>).</item>
/// <item><b>Items in the phone's own trash stay hidden</b> (Android's default): they count as gone from the phone.</item>
/// <item><b>Originals only (decision D4):</b> every read asks for the original (<see cref="MediaStore.SetRequireOriginal"/>). Without it
/// Android would hand over a copy with the place cut out of the photo. That needs the photo location permission, which is why
/// <see cref="ReadsOriginals"/> is true only when it is granted.</item>
/// <item><b>A read can start in the middle:</b> the file descriptor Android gives is detached into a .NET <see cref="FileStream"/>,
/// which can seek, so an upload resumes from its saved place without reading the start again.</item>
/// </list>
/// </summary>
public sealed class MediaStorePhoneMedia(Context context, IBackupPermissions permissions) : IPhoneMedia
{
    private static readonly string[] Types =
        [MediaStoreRules.MediaTypeImage.ToString(System.Globalization.CultureInfo.InvariantCulture), MediaStoreRules.MediaTypeVideo.ToString(System.Globalization.CultureInfo.InvariantCulture)];

    public bool ReadsOriginals => permissions.Read().PhotoLocation;

    /// <summary>The names of the external volumes ("external_primary", and an SD card's own name).</summary>
    public IReadOnlyList<string> Volumes() =>
        [.. MediaStore.GetExternalVolumeNames(context) ?? []];

    public async IAsyncEnumerable<PhoneItem> ListAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var volume in Volumes())
        {
            // The query and the cursor run on a worker thread: a big library takes a moment to read.
            var items = await Task.Run(() => ReadVolume(volume, cancellationToken), cancellationToken);
            foreach (var item in items)
            {
                yield return item;
            }
        }
    }

    public Task<Stream> OpenReadAsync(string itemId, long fromOffset, CancellationToken cancellationToken) =>
        Task.Run(() => OpenOriginal(itemId, fromOffset), cancellationToken);

    /// <summary>The address of an item, or null when the id is not one of ours.</summary>
    public static AndroidUri? UriOf(string itemId)
    {
        if (!MediaStoreRules.TryParseItemId(itemId, out var volume, out var id))
        {
            return null;
        }

        var collection = MediaStore.Files.GetContentUri(volume);
        return collection is null ? null : ContentUris.WithAppendedId(collection, id);
    }

    private List<PhoneItem> ReadVolume(string volume, CancellationToken cancellationToken)
    {
        var collection = MediaStore.Files.GetContentUri(volume) ?? throw new IOException($"The volume {volume} has no media list.");
        var api = (int)Build.VERSION.SdkInt;
        var columns = MediaStoreRules.Columns(api).ToArray();
        const string selection = "media_type IN (?, ?)";

        using var signal = new CancellationSignal();
        using var registration = cancellationToken.Register(signal.Cancel);

        Android.Database.ICursor? cursor;
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) // 30 = MediaStoreRules.FirstApiWithGeneration (the analyzer wants a plain number)
        {
            var query = new Bundle();
            query.PutString(ContentResolver.QueryArgSqlSelection, selection);
            query.PutStringArray(ContentResolver.QueryArgSqlSelectionArgs, Types);
            query.PutInt(MediaStore.QueryArgMatchPending, (int)MediaStoreMatchBehavior.Include);
            cursor = context.ContentResolver!.Query(collection, columns, query, signal);
        }
        else
        {
#pragma warning disable CS0618, CA1422 // Android 10 has no other way to see items that are still being written
            var withPending = MediaStore.SetIncludePending(collection);
#pragma warning restore CS0618, CA1422
            cursor = context.ContentResolver!.Query(withPending, columns, selection, Types, null, signal);
        }

        using (cursor ?? throw new IOException("Android did not answer the photo list."))
        {
            var id = cursor.GetColumnIndexOrThrow("_id");
            var name = cursor.GetColumnIndexOrThrow("_display_name");
            var mime = cursor.GetColumnIndexOrThrow("mime_type");
            var size = cursor.GetColumnIndexOrThrow("_size");
            var modified = cursor.GetColumnIndexOrThrow("date_modified");
            var taken = cursor.GetColumnIndexOrThrow("datetaken");
            var pending = cursor.GetColumnIndexOrThrow("is_pending");
            var folder = cursor.GetColumnIndexOrThrow("relative_path");
            var bucket = cursor.GetColumnIndexOrThrow("bucket_display_name");
            var generation = api >= MediaStoreRules.FirstApiWithGeneration ? cursor.GetColumnIndexOrThrow("generation_modified") : -1;

            var items = new List<PhoneItem>(cursor.Count);
            while (cursor.MoveToNext())
            {
                cancellationToken.ThrowIfCancellationRequested();
                items.Add(MediaStoreRules.ToItem(
                    volume,
                    cursor.GetLong(id),
                    cursor.GetString(name),
                    cursor.GetString(mime),
                    cursor.IsNull(size) ? 0 : cursor.GetLong(size),
                    cursor.IsNull(modified) ? 0 : cursor.GetLong(modified),
                    cursor.IsNull(taken) ? null : cursor.GetLong(taken),
                    generation >= 0 && !cursor.IsNull(generation) ? cursor.GetLong(generation) : null,
                    !cursor.IsNull(pending) && cursor.GetInt(pending) != 0,
                    cursor.GetString(folder),
                    cursor.GetString(bucket)));
            }

            return items;
        }
    }

    private Stream OpenOriginal(string itemId, long fromOffset)
    {
        var uri = UriOf(itemId) ?? throw new FileNotFoundException($"{itemId} is not a photo list id.");
        try
        {
            return OpenDescriptor(MediaStore.SetRequireOriginal(uri), fromOffset);
        }
        catch (Java.IO.FileNotFoundException exception)
        {
            throw new FileNotFoundException(exception.Message, exception);
        }
        catch (Java.Lang.SecurityException exception)
        {
            throw new UnauthorizedAccessException(exception.Message, exception);
        }
        catch (Java.Lang.UnsupportedOperationException exception)
        {
            // "Caller must hold ACCESS_MEDIA_LOCATION": the photo location permission was taken away.
            throw new UnauthorizedAccessException(exception.Message, exception);
        }
    }

    /// <summary>
    /// Opens an address as a file descriptor and hands it to .NET as a stream that can seek. The descriptor is DETACHED from Android's object,
    /// so the stream owns it and closing the stream closes it.
    /// </summary>
    internal Stream OpenDescriptor(AndroidUri uri, long fromOffset)
    {
        using var descriptor = context.ContentResolver!.OpenFileDescriptor(uri, "r") ?? throw new FileNotFoundException(uri.ToString());
        var handle = new SafeFileHandle((nint)descriptor.DetachFd(), ownsHandle: true);
        var stream = new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: false);
        if (fromOffset > 0)
        {
            stream.Seek(fromOffset, SeekOrigin.Begin);
        }

        return stream;
    }
}
