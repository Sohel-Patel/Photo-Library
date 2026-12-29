#if DEBUG
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Android.Content;
using Android.Media;
using Android.Provider;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Mobile.Media;
using PhotoLibrary.Mobile.PhoneAccess;
using AndroidUri = Android.Net.Uri;

namespace PhotoLibrary.Mobile.DebugMedia;

// DEBUG BUILDS ONLY (task 3.8b). This whole file sits inside one #if DEBUG, the page next to it too, and the only place that uses them
// (MauiProgram) does too: the Release app has no class, no route and no command for them (the text tests in PhotoLibrary.Mobile.Tests
// and check 3.5 part C, which reads the compiled Release files, prove it).
//
// Why it exists: check 3.8 part A must look at the REAL Android photo list on a real phone, and a Release-like app has no reason to
// carry a way to create test items, read a photo "the wrong way", or count how many sizes in the list are stale. The check types one of
// these commands into the page and reads the answer.

/// <summary>
/// The Debug media test commands (typed by the check): <c>scan</c>, <c>find NAME</c>, <c>index PATH</c>, <c>pending-create NAME KB</c>,
/// <c>pending-done NAME</c>, <c>delete-owned NAME</c>, <c>read ID original|plain</c>, <c>audit [MAX]</c>, <c>permissions</c>, <c>folders</c>. Every answer is one line of
/// <c>word key=value key=value</c>, so the check can read it without guessing. Only <c>folders</c> (task 5.2a) answers several lines: a head line and one line per folder.
/// </summary>
public sealed class DebugMediaHost(Context context, AndroidBackupPermissions permissions) : IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<string> _log = [];
    private readonly MediaStorePhoneMedia _media = new(context, permissions);
    private readonly Dictionary<string, AndroidUri> _owned = [];

    public event Action? Changed;

    public bool IsBusy { get; private set; }

    public string CommandResult { get; private set; } = "";

    public int CommandsDone { get; private set; }

    public PermissionSnapshotText Permissions => new(permissions.Read());

    public IReadOnlyList<string> LogLines
    {
        get
        {
            lock (_lock)
            {
                return [.. _log];
            }
        }
    }

    public async Task RunCommandAsync(string line)
    {
        if (IsBusy)
        {
            CommandResult = "busy: wait for the last command";
            Raise();
            return;
        }

        IsBusy = true;
        CommandResult = $"working: {line}";
        Raise();
        try
        {
            CommandResult = await ExecuteAsync(line.Trim());
        }
        catch (Exception exception)
        {
            CommandResult = $"FAILED: {exception.GetType().Name}: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
            CommandsDone++;
            Note($"command '{line}' -> {CommandResult}");
            Raise();
        }
    }

    private async Task<string> ExecuteAsync(string line)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return "empty command";
        }

        switch (words[0])
        {
            case "permissions" when words.Length == 1:
                return $"permissions {Permissions}";

            case "folders" when words.Length == 1:
                return await Task.Run(CountFolders);

            case "scan" when words.Length == 1:
                return await ScanAsync();

            case "find" when words.Length == 2:
                return await FindAsync(words[1]);

            case "index" when words.Length == 2:
                return await IndexAsync(words[1]);

            case "pending-create" when words.Length == 3:
                return await Task.Run(() => CreatePending(words[1], long.Parse(words[2], CultureInfo.InvariantCulture)));

            case "pending-done" when words.Length == 2:
                return FinishPending(words[1]);

            case "delete-owned" when words.Length == 2:
                return DeleteOwned(words[1]);

            case "read" when words.Length is 3 or 4 && words[2] is "original" or "plain":
                return await ReadAsync(words[1], original: words[2] == "original", fromOffset: words.Length == 4 ? long.Parse(words[3], CultureInfo.InvariantCulture) : 0);

            case "audit" when words.Length is 1 or 2:
                return await AuditAsync(words.Length == 2 ? int.Parse(words[1], CultureInfo.InvariantCulture) : int.MaxValue);

            default:
                return $"unknown command: {line}";
        }
    }

    // ---------------------------------------------------------------- where the pictures are (task 5.2a): counts only

    /// <summary>
    /// How many photos and videos are in each place: volume, RELATIVE_PATH, album (BUCKET_DISPLAY_NAME) and the app that made them
    /// (OWNER_PACKAGE_NAME). It never asks Android for a file name or a full path, so an answer can hold none. An owner of <c>none</c> means
    /// Android gave nothing: the file has no owner, or this Android version hides it from this app. <c>cannot-read</c> means the column itself
    /// was refused.
    /// </summary>
    private string CountFolders()
    {
        string[] columns = ["relative_path", "bucket_display_name", "media_type"];
        const string selection = "media_type IN (1, 3)";
        var counts = new SortedDictionary<(string Volume, string Path, string Album, string Owner), (int Images, int Videos)>();
        var ownerReadable = true;

        foreach (var volume in _media.Volumes())
        {
            var collection = MediaStore.Files.GetContentUri(volume) ?? throw new IOException($"The volume {volume} has no media list.");

            Android.Database.ICursor? cursor;
            try
            {
                cursor = context.ContentResolver!.Query(collection, [.. columns, "owner_package_name"], selection, null, null);
            }
            catch (Exception exception) when (exception is Java.Lang.IllegalArgumentException or Java.Lang.SecurityException or Android.Database.Sqlite.SQLiteException)
            {
                ownerReadable = false;
                Note($"owner_package_name was refused: {exception.GetType().Name}");
                cursor = context.ContentResolver!.Query(collection, columns, selection, null, null);
            }

            using (cursor ?? throw new IOException("Android did not answer the photo list."))
            {
                var path = cursor.GetColumnIndexOrThrow("relative_path");
                var album = cursor.GetColumnIndexOrThrow("bucket_display_name");
                var type = cursor.GetColumnIndexOrThrow("media_type");
                var owner = cursor.GetColumnIndex("owner_package_name");
                while (cursor.MoveToNext())
                {
                    var key = (
                        volume,
                        cursor.GetString(path) ?? "",
                        cursor.GetString(album) ?? "",
                        owner < 0 ? "cannot-read" : cursor.GetString(owner) ?? "none");
                    var (images, videos) = counts.GetValueOrDefault(key);
                    counts[key] = cursor.GetInt(type) == MediaStoreRules.MediaTypeVideo ? (images, videos + 1) : (images + 1, videos);
                }
            }
        }

        var camera = counts.Where(c => CameraFolderRules.IsCameraFolder(c.Key.Path)).Select(c => c.Value).ToList();
        var other = counts.Where(c => !CameraFolderRules.IsCameraFolder(c.Key.Path)).Select(c => c.Value).ToList();
        var head = string.Create(
            CultureInfo.InvariantCulture,
            $"folders total={counts.Values.Sum(c => c.Images + c.Videos)} camera-images={camera.Sum(c => c.Images)} camera-videos={camera.Sum(c => c.Videos)} other-images={other.Sum(c => c.Images)} other-videos={other.Sum(c => c.Videos)} groups={counts.Count} owner-column={(ownerReadable ? "readable" : "cannot-read")} volumes={string.Join(',', _media.Volumes())}");
        var lines = counts.Select(c => string.Create(
            CultureInfo.InvariantCulture,
            $"folder volume={c.Key.Volume} images={c.Value.Images} videos={c.Value.Videos} path=\"{c.Key.Path}\" album=\"{c.Key.Album}\" owner={c.Key.Owner} camera={CameraFolderRules.IsCameraFolder(c.Key.Path).ToString().ToLowerInvariant()}"));
        return string.Join('\n', lines.Prepend(head));
    }

    // ---------------------------------------------------------------- the list

    private async Task<List<PhoneItem>> ListAllAsync()
    {
        var items = new List<PhoneItem>();
        await foreach (var item in _media.ListAsync(CancellationToken.None))
        {
            items.Add(item);
        }

        return items;
    }

    private async Task<string> ScanAsync()
    {
        var watch = Stopwatch.StartNew();
        var items = await ListAllAsync();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"scan total={items.Count} images={items.Count(i => i.MimeType.StartsWith("image/", StringComparison.Ordinal))} videos={items.Count(i => i.MimeType.StartsWith("video/", StringComparison.Ordinal))} pending={items.Count(i => i.IsPending)} camera={items.Count(i => CameraFolderRules.IsInChoice(BackupChoice.CameraOnly, i))} withTaken={items.Count(i => i.TakenUnixMs is not null)} withGeneration={items.Count(i => i.Generation is not null)} volumes={string.Join(',', _media.Volumes())} reads-originals={_media.ReadsOriginals.ToString().ToLowerInvariant()} ms={watch.ElapsedMilliseconds}");
    }

    private async Task<string> FindAsync(string name)
    {
        var found = (await ListAllAsync()).Where(i => i.FileName == name).ToList();
        if (found.Count == 0)
        {
            return $"notfound name={name}";
        }

        var item = found[0];
        return string.Create(
            CultureInfo.InvariantCulture,
            $"found name={item.FileName} id={item.Id} size={item.SizeBytes} mime={item.MimeType} modified={item.ModifiedUnixMs} taken={item.TakenUnixMs?.ToString(CultureInfo.InvariantCulture) ?? "none"} gen={item.Generation?.ToString(CultureInfo.InvariantCulture) ?? "none"} pending={item.IsPending.ToString().ToLowerInvariant()} count={found.Count} camera={CameraFolderRules.IsCameraFolder(item.Folder).ToString().ToLowerInvariant()} folder={item.Folder}");
    }

    // ---------------------------------------------------------------- files pushed from the PC (adb push) become items after a scan of their path

    private async Task<string> IndexAsync(string path)
    {
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        MediaScannerConnection.ScanFile(context, [path], null, new ScanDone(done));
        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(20)));
        return finished == done.Task ? $"indexed path={path} uri={await done.Task}" : $"FAILED: Android did not finish scanning {path} in 20 s";
    }

    private sealed class ScanDone(TaskCompletionSource<string> done) : Java.Lang.Object, MediaScannerConnection.IOnScanCompletedListener
    {
        public void OnScanCompleted(string? path, AndroidUri? uri) => done.TrySetResult(uri?.ToString() ?? "none");
    }

    // ---------------------------------------------------------------- an item that is still being written

    /// <summary>An image of this app's own, IS_PENDING = 1, with made-up bytes: Android lists it only when asked to include pending items.</summary>
    private string CreatePending(string name, long kilobytes)
    {
        var resolver = context.ContentResolver!;
        var values = new ContentValues();
        values.Put("_display_name", name);
        values.Put("mime_type", "image/jpeg");
        values.Put("relative_path", "Pictures/PL-check-3-8");
        values.Put("is_pending", 1);
        var uri = resolver.Insert(MediaStore.Images.Media.GetContentUri(MediaStore.VolumeExternalPrimary)!, values)
            ?? throw new IOException("Android did not create the item.");
        _owned[name] = uri;

        using var output = resolver.OpenOutputStream(uri) ?? throw new IOException("Android did not open the new item for writing.");
        var random = new Random(name.Aggregate(17, (hash, c) => unchecked((hash * 31) + c)));
        var buffer = new byte[64 * 1024];
        for (long written = 0; written < kilobytes * 1024; written += buffer.Length)
        {
            random.NextBytes(buffer);
            output.Write(buffer, 0, (int)Math.Min(buffer.Length, (kilobytes * 1024) - written));
        }

        return $"created name={name} uri={uri} pending=true";
    }

    private string FinishPending(string name)
    {
        var uri = _owned.GetValueOrDefault(name) ?? throw new IOException($"{name} was not created here.");
        var values = new ContentValues();
        values.Put("is_pending", 0);
        var rows = context.ContentResolver!.Update(uri, values, null, null);
        return $"finished name={name} rows={rows}";
    }

    private string DeleteOwned(string name)
    {
        if (!_owned.Remove(name, out var uri))
        {
            return $"deleted name={name} rows=0";
        }

        return $"deleted name={name} rows={context.ContentResolver!.Delete(uri, null, null)}";
    }

    // ---------------------------------------------------------------- reading

    /// <summary>
    /// Reads a whole item and says its SHA-256, its size and whether the place (GPS) is in it. <c>original</c> is the way the backup reads
    /// (the same <see cref="MediaStorePhoneMedia.OpenReadAsync"/>); <c>plain</c> opens the item WITHOUT asking for the original: it is the
    /// negative control, Android then hands over a copy with the place cut out.
    /// </summary>
    private async Task<string> ReadAsync(string itemId, bool original, long fromOffset)
    {
        await using var stream = original
            ? await _media.OpenReadAsync(itemId, fromOffset, CancellationToken.None)
            : _media.OpenDescriptor(MediaStorePhoneMedia.UriOf(itemId) ?? throw new FileNotFoundException(itemId), fromOffset);

        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        var bytes = memory.ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));

        var gps = false;
        try
        {
            using var exif = new ExifInterface(new MemoryStream(bytes));
            gps = exif.GetAttribute("GPSLatitude") is { Length: > 0 };
        }
        catch (Exception exception) when (exception is Java.IO.IOException or IOException)
        {
            // Not a picture Android can read the details of (a video, or made-up bytes): no place.
        }

        return $"read id={itemId} mode={(original ? "original" : "plain")} from={fromOffset} bytes={bytes.Length} sha={sha} gps={gps.ToString().ToLowerInvariant()}";
    }

    /// <summary>
    /// For every item (not pending ones: Android does not let anyone but the owner read them): is the size in the list the size of the
    /// file we get? A stale size would make the fingerprint step say "the file changed" every time, so this is MEASURED, not guessed.
    /// </summary>
    private async Task<string> AuditAsync(int max)
    {
        var watch = Stopwatch.StartNew();
        var items = (await ListAllAsync()).Where(i => !i.IsPending).Take(max).ToList();
        var different = new List<string>();
        var unreadable = new List<string>();
        var equal = 0;
        foreach (var item in items)
        {
            try
            {
                await using var stream = await _media.OpenReadAsync(item.Id, 0, CancellationToken.None);
                if (stream.Length == item.SizeBytes)
                {
                    equal++;
                }
                else
                {
                    different.Add($"{item.FileName}:{item.SizeBytes}!={stream.Length}");
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                unreadable.Add($"{item.FileName}:{exception.GetType().Name}");
            }
        }

        foreach (var line in different.Take(10))
        {
            Note($"size differs: {line}");
        }

        foreach (var line in unreadable.Take(10))
        {
            Note($"unreadable: {line}");
        }

        return string.Create(CultureInfo.InvariantCulture, $"audit items={items.Count} equal={equal} different={different.Count} unreadable={unreadable.Count} ms={watch.ElapsedMilliseconds}");
    }

    private void Note(string text)
    {
        lock (_lock)
        {
            _log.Add($"{DateTime.Now:HH:mm:ss} {text}");
            if (_log.Count > 300)
            {
                _log.RemoveRange(0, _log.Count - 300);
            }
        }
    }

    private void Raise() => Changed?.Invoke();

    public void Dispose()
    {
    }
}

/// <summary>The permissions as one line for the Debug page.</summary>
public sealed record PermissionSnapshotText(PhotoLibrary.Backup.App.PermissionSnapshot Snapshot)
{
    public override string ToString() =>
        $"photos={Snapshot.Photos} location={Snapshot.PhotoLocation} notifications={Snapshot.Notifications} can-ask-photos={Snapshot.CanAskPhotos}";
}
#endif
