namespace PhotoLibrary.Backup.Phone;

/// <summary>
/// A folder of files that pretends to be the phone's photo list: every file in it (and its sub-folders) is one item. Tests and
/// the Debug check 3.7 use it, so the backup rules run without an Android phone.
/// <para>
/// It can fake everything the Android version reports: the item id, file name, type, modified date, generation, the pending flag,
/// a changed or removed file, a slow or failing read, and "the original files are not readable" (<see cref="ReadsOriginals"/>).
/// The faking methods take the file's path inside the folder (with <c>/</c>), which is also the item's id unless you change it.
/// The sub-folder a file is in is its <see cref="PhoneItem.Folder"/> (<c>DCIM/Camera/</c>), so a test phone has a camera folder too.
/// </para>
/// </summary>
public sealed class FolderPhoneMedia : IPhoneMedia
{
    private readonly string _root;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Pretend> _pretend = new(StringComparer.Ordinal);

    public FolderPhoneMedia(string folder)
    {
        _root = Path.GetFullPath(folder);
        Directory.CreateDirectory(_root);
    }

    /// <summary>False: pretend Android would hand over copies (no photo location permission), so the engine must not start.</summary>
    public bool ReadsOriginals { get; set; } = true;

    // ---------------------------------------------------------------- pretending

    public void SetPending(string path, bool pending) => Change(path, p => p.IsPending = pending);

    public void SetId(string path, string id) => Change(path, p => p.Id = id);

    public void SetFileName(string path, string fileName) => Change(path, p => p.FileName = fileName);

    public void SetMimeType(string path, string mimeType) => Change(path, p => p.MimeType = mimeType);

    public void SetModified(string path, long unixMs) => Change(path, p => p.ModifiedMs = unixMs);

    /// <summary>Pretends the phone knows a "date taken" for this file (MediaStore DATE_TAKEN); null = it does not.</summary>
    public void SetTaken(string path, long? unixMs) => Change(path, p => p.TakenMs = unixMs);

    /// <summary>Pretends the photo was moved to another folder of the phone (<c>Pictures/Holiday/</c>): the same item id, name and bytes, as Android does it.</summary>
    public void MoveTo(string path, string folder) => Change(path, p => p.Folder = folder);

    /// <summary>MediaStore's "generation modified" (null = Android 10, which has none).</summary>
    public void SetGeneration(string path, long? generation) => Change(path, p => p.Generation = generation);

    /// <summary>Every read of this file waits first.</summary>
    public void SlowReads(string path, TimeSpan delayPerRead) => Change(path, p => p.DelayPerRead = delayPerRead);

    /// <summary>Reading this file throws an <see cref="IOException"/> after this many bytes (null = works again).</summary>
    public void FailReads(string path, long? afterBytes) => Change(path, p => p.FailAfterBytes = afterBytes);

    /// <summary>The file is changed on the phone (new bytes, and a modified date one second later, so the change is seen).</summary>
    public void ChangeFile(string path, byte[] newContent)
    {
        var full = Resolve(path);
        var before = File.GetLastWriteTimeUtc(full);
        File.WriteAllBytes(full, newContent);
        File.SetLastWriteTimeUtc(full, before.AddSeconds(1));
        Change(path, p => p.ModifiedMs = null); // read it from the file again
    }

    /// <summary>The file is deleted on the phone.</summary>
    public void RemoveFile(string path)
    {
        File.Delete(Resolve(path));
        lock (_lock)
        {
            _pretend.Remove(Key(path));
        }
    }

    // ---------------------------------------------------------------- IPhoneMedia

    public async IAsyncEnumerable<PhoneItem> ListAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield(); // a real photo list is not instant either

        var files = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileInfo info;
            try
            {
                info = new FileInfo(Resolve(path));
                if (!info.Exists)
                {
                    continue;
                }
            }
            catch (IOException)
            {
                continue; // vanished while listing
            }

            Pretend? p;
            lock (_lock)
            {
                _pretend.TryGetValue(path, out p);
            }

            var folder = p?.Folder ?? (path.Contains('/', StringComparison.Ordinal) ? path[..(path.LastIndexOf('/') + 1)] : null);
            yield return new PhoneItem(
                Id: p?.Id ?? path,
                FileName: p?.FileName ?? info.Name,
                MimeType: p?.MimeType ?? MimeTypeOf(info.Name),
                SizeBytes: info.Length,
                ModifiedUnixMs: p?.ModifiedMs ?? new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                Generation: p?.Generation,
                IsPending: p?.IsPending ?? false,
                TakenUnixMs: p?.TakenMs,
                Folder: folder,
                Bucket: folder is null ? null : PhoneFolders.Album(folder));
        }
    }

    public Task<Stream> OpenReadAsync(string itemId, long fromOffset, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var path = PathOfId(itemId);
        var full = Resolve(path);

        var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.SequentialScan);
        try
        {
            if (fromOffset > 0)
            {
                file.Seek(fromOffset, SeekOrigin.Begin);
            }
        }
        catch
        {
            file.Dispose();
            throw;
        }

        Pretend? p;
        lock (_lock)
        {
            _pretend.TryGetValue(path, out p);
        }

        Stream result = file;
        if (p is { DelayPerRead: not null } or { FailAfterBytes: not null })
        {
            result = new FakeReadStream(file, p.DelayPerRead ?? default, p.FailAfterBytes);
        }

        return Task.FromResult(result);
    }

    // ---------------------------------------------------------------- private

    private sealed class Pretend
    {
        public string? Id { get; set; }

        public string? FileName { get; set; }

        public string? MimeType { get; set; }

        public string? Folder { get; set; }

        public long? ModifiedMs { get; set; }

        public long? Generation { get; set; }

        public long? TakenMs { get; set; }

        public bool IsPending { get; set; }

        public TimeSpan? DelayPerRead { get; set; }

        public long? FailAfterBytes { get; set; }
    }

    private static string Key(string path) => path.Replace('\\', '/');

    private void Change(string path, Action<Pretend> change)
    {
        lock (_lock)
        {
            var key = Key(path);
            if (!_pretend.TryGetValue(key, out var p))
            {
                p = new Pretend();
                _pretend[key] = p;
            }

            change(p);
        }
    }

    // An item id is the path inside the folder, unless a test gave it another id.
    private string PathOfId(string itemId)
    {
        lock (_lock)
        {
            foreach (var (path, p) in _pretend)
            {
                if (p.Id == itemId)
                {
                    return path;
                }
            }
        }

        return itemId;
    }

    // The full path of a file inside the folder. Anything that points outside it is refused.
    private string Resolve(string path)
    {
        var full = Path.GetFullPath(Path.Combine(_root, path));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The path is outside the phone's folder.", nameof(path));
        }

        return full;
    }

    private static string MimeTypeOf(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".heic" => "image/heic",
        ".heif" => "image/heif",
        ".mp4" => "video/mp4",
        ".mov" => "video/quicktime",
        ".3gp" => "video/3gpp",
        ".mkv" => "video/x-matroska",
        _ => "application/octet-stream",
    };
}
