using System.Buffers;
using System.Security.Cryptography;

using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Fingerprints;

/// <summary>What happened to one item's fingerprint.</summary>
public enum FingerprintOutcome
{
    /// <summary>The saved fingerprint is still valid for the file as it is: no file was read.</summary>
    AlreadyKnown,

    /// <summary>The file was read once and its fingerprint is saved (the item is Hashed now).</summary>
    Computed,

    /// <summary>The file changed while it was read (fewer or more bytes than its size, or the list row changed meanwhile). Nothing was saved; the next scan sees the change.</summary>
    FileChanged,

    /// <summary>The item is not on the phone any more. Nothing was saved.</summary>
    Gone,

    /// <summary>The phone would not give the bytes (a read error). The sentence is saved as the item's last problem.</summary>
    Unreadable,

    /// <summary>Not read on purpose: the item is too big for the server, or already gone from the phone.</summary>
    Skipped,
}

public sealed record FingerprintResult(string ItemId, FingerprintOutcome Outcome, string? Sha256, long BytesRead, string? Problem);

public sealed class FingerprintOptions
{
    /// <summary>
    /// Runs on the fingerprint thread after every chunk (1 MB) with the bytes read so far for this file. It may block (a pause)
    /// or throw <see cref="OperationCanceledException"/>. Also the place for progress numbers.
    /// </summary>
    public Action<long, CancellationToken>? AfterEachChunk { get; init; }

    /// <summary>The thread that does the reading. When null, the Fingerprinter makes (and later disposes) its own.</summary>
    public FingerprintThread? Thread { get; init; }
}

/// <summary>
/// Makes the SHA-256 fingerprint of a phone item. The server needs it BEFORE the upload (to skip duplicates and to refuse
/// photos deleted forever).
/// <list type="bullet">
/// <item>Each file is read ONCE per change: the fingerprint is saved with the size, modified date and generation it belongs to.</item>
/// <item>Streaming, 1 MB at a time: a 4 GB video never sits in memory.</item>
/// <item>Runs on ONE dedicated background thread, one file at a time; Stop is looked at after every 1 MB.</item>
/// </list>
/// </summary>
public sealed class Fingerprinter : IDisposable
{
    /// <summary>The size of one read.</summary>
    public const int ChunkBytes = 1024 * 1024;

    private readonly IPhoneMedia _media;
    private readonly BackupStore _store;
    private readonly FingerprintOptions _options;
    private readonly FingerprintThread _thread;
    private readonly bool _ownsThread;

    public Fingerprinter(IPhoneMedia media, BackupStore store, FingerprintOptions? options = null)
    {
        _media = media;
        _store = store;
        _options = options ?? new FingerprintOptions();
        _ownsThread = _options.Thread is null;
        _thread = _options.Thread ?? new FingerprintThread();
    }

    /// <summary>Fingerprints the items one after the other, in the order given. Cancel to stop: the item being read is left as it was.</summary>
    public async Task<IReadOnlyList<FingerprintResult>> FingerprintAsync(IEnumerable<BackupItemInfo> items, CancellationToken cancellationToken)
    {
        var results = new List<FingerprintResult>();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await FingerprintAsync(item, cancellationToken));
        }

        return results;
    }

    public async Task<FingerprintResult> FingerprintAsync(BackupItemInfo item, CancellationToken cancellationToken)
    {
        if (item.IsGone || item.State == BackupItemState.TooBig)
        {
            return new FingerprintResult(item.ItemId, FingerprintOutcome.Skipped, null, 0, null);
        }

        if (item.HasValidFingerprint)
        {
            return new FingerprintResult(item.ItemId, FingerprintOutcome.AlreadyKnown, item.Sha256, 0, null);
        }

        string sha;
        long bytesRead;
        try
        {
            await using var stream = await _media.OpenReadAsync(item.ItemId, 0, cancellationToken);
            (sha, bytesRead) = await _thread.RunAsync(() => Hash(stream, cancellationToken), cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new FingerprintResult(item.ItemId, FingerprintOutcome.Gone, null, 0, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var problem = $"The phone would not give the file to read ({ex.Message}).";
            await _store.NoteProblemAsync(item.ItemId, problem, cancellationToken);
            return new FingerprintResult(item.ItemId, FingerprintOutcome.Unreadable, null, 0, problem);
        }

        // A file that changed while we read it gives another number of bytes than the list said.
        if (bytesRead != item.SizeBytes
            || !await _store.SaveFingerprintAsync(item, sha, cancellationToken))
        {
            return new FingerprintResult(item.ItemId, FingerprintOutcome.FileChanged, null, bytesRead, "The file changed while it was being read.");
        }

        return new FingerprintResult(item.ItemId, FingerprintOutcome.Computed, sha, bytesRead, null);
    }

    // Runs on the dedicated thread.
    private (string Sha, long Bytes) Hash(Stream stream, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        try
        {
            long total = 0;
            cancellationToken.ThrowIfCancellationRequested();
            int read;
            while ((read = stream.Read(buffer, 0, ChunkBytes)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                total += read;
                cancellationToken.ThrowIfCancellationRequested();
                _options.AfterEachChunk?.Invoke(total, cancellationToken);
            }

            return (Convert.ToHexStringLower(hash.GetHashAndReset()), total);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void Dispose()
    {
        if (_ownsThread)
        {
            _thread.Dispose();
        }
    }
}
