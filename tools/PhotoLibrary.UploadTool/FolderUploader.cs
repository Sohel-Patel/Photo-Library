using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using PhotoLibrary.Contracts.Assets;

namespace PhotoLibrary.UploadTool;

/// <summary>A file that is not on the server after the run, and why.</summary>
public sealed record NotSavedFile(string RelativePath, string Reason);

/// <summary>The result of one run.</summary>
/// <param name="Found">Photos and videos found in the folder.</param>
/// <param name="Ignored">Other files (by extension), not sent.</param>
/// <param name="SameFileInFolder">Exact copies of another file in the folder: sent only once.</param>
/// <param name="AlreadyOnServer">Files the server already had before this run.</param>
/// <param name="Uploaded">Files uploaded now AND confirmed by the server.</param>
/// <param name="NotSaved">Files that are not on the server after this run.</param>
/// <param name="DeletedOnServer">Files the user deleted forever on the server: skipped, not uploaded again (task 3.6).</param>
public sealed record UploadSummary(
    int Found, int Ignored, int SameFileInFolder, int AlreadyOnServer, int Uploaded, IReadOnlyList<NotSavedFile> NotSaved,
    int DeletedOnServer = 0)
{
    public void Print(TextWriter output)
    {
        output.WriteLine();
        output.WriteLine($"Found:              {Found} photos and videos ({Ignored} other files ignored)");
        output.WriteLine($"Same file twice:    {SameFileInFolder} (sent once)");
        output.WriteLine($"Already on server:  {AlreadyOnServer}");
        output.WriteLine($"{DeletedOnServer} deleted forever on the server, skipped");
        output.WriteLine($"Uploaded now:       {Uploaded}");
        output.WriteLine($"NOT saved:          {NotSaved.Count}");
        foreach (var file in NotSaved)
        {
            output.WriteLine($"  {file.RelativePath}: {file.Reason}");
        }
    }
}

/// <summary>
/// Backs up one folder, in the same steps as the phone app (see "Backup flow" in docs/plan.md):
/// find files, hash them, ask the server which ones it is missing, upload those with tus, and then
/// ask again: a file counts as uploaded only when the server says it has it now.
/// </summary>
public sealed class FolderUploader(HttpClient http, TextWriter log)
{
    /// <summary>
    /// Only to skip files that are clearly not photos or videos (like desktop.ini or .txt).
    /// The server checks the real type from the file's bytes anyway.
    /// </summary>
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".mp4", ".mov", ".3gp", ".3g2",
    };

    public async Task<UploadSummary> RunAsync(UploadToolOptions options, string password, CancellationToken cancellationToken)
    {
        // 1. Find the files.
        var search = options.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var allFiles = Directory.GetFiles(options.Folder, "*", search);
        var mediaFiles = allFiles.Where(f => MediaExtensions.Contains(Path.GetExtension(f))).Order().ToList();
        log.WriteLine($"Found {mediaFiles.Count} photos and videos in {options.Folder}.");

        // 2. Log in.
        var session = new ApiSession(http);
        await session.LoginAsync(options.UserName, password, options.DeviceName, cancellationToken);
        log.WriteLine($"Logged in as {options.UserName}.");

        // 3. Hash every file. The same bytes twice in the folder are sent only once.
        var byHash = new Dictionary<string, LocalFile>();
        var sameFileInFolder = 0;
        foreach (var path in mediaFiles)
        {
            var file = await HashAsync(path, options.Folder, cancellationToken);
            if (!byHash.TryAdd(file.Sha256, file))
            {
                sameFileInFolder++;
            }
        }

        // 4. Which files does the server not have yet?
        var (missing, deletedOnServer) = await CheckAsync(session, byHash.Keys, options.CheckBatchSize, cancellationToken);
        var alreadyOnServer = byHash.Count - missing.Count - deletedOnServer.Count;
        log.WriteLine($"{alreadyOnServer} already on the server, {missing.Count} to upload.");
        if (deletedOnServer.Count > 0)
        {
            log.WriteLine($"{deletedOnServer.Count} deleted forever on the server, skipped.");
        }

        // 5. Upload them, one after the other.
        var tus = new TusUploader(session, options.ChunkSizeBytes, log);
        var sent = new List<LocalFile>();
        var notSaved = new List<NotSavedFile>();
        var number = 0;

        foreach (var hash in missing)
        {
            var file = byHash[hash];
            number++;
            log.WriteLine($"Uploading {number}/{missing.Count}: {file.RelativePath} ({FormatSize(file.SizeBytes)})");

            var result = await tus.UploadAsync(file, cancellationToken);
            switch (result.Outcome)
            {
                case TusOutcome.Sent:
                    sent.Add(file);
                    break;
                case TusOutcome.AlreadyOnServer:
                    alreadyOnServer++; // saved by someone else (for example the phone) a moment ago
                    break;
                default:
                    notSaved.Add(new NotSavedFile(file.RelativePath, result.Reason));
                    log.WriteLine($"    not sent: {result.Reason}");
                    break;
            }
        }

        // 6. Confirm. The last PATCH does not say whether the server KEPT the file (it may refuse it
        //    after the upload, for example when it is not really a photo), so ask once more.
        var (stillMissingList, nowDeleted) = await CheckAsync(session, sent.Select(f => f.Sha256), options.CheckBatchSize, cancellationToken);
        var stillMissing = stillMissingList.ToHashSet();
        var refusedAsDeleted = nowDeleted.ToHashSet();
        foreach (var file in sent.Where(f => stillMissing.Contains(f.Sha256)))
        {
            notSaved.Add(new NotSavedFile(file.RelativePath,
                "uploaded, but the server did not keep it (not a supported photo or video, or a storage limit was reached; see the server log)"));
        }

        foreach (var file in sent.Where(f => refusedAsDeleted.Contains(f.Sha256)))
        {
            notSaved.Add(new NotSavedFile(file.RelativePath,
                "uploaded, but the server did not keep it: it was deleted forever on the server"));
        }

        return new UploadSummary(
            Found: mediaFiles.Count,
            Ignored: allFiles.Length - mediaFiles.Count,
            SameFileInFolder: sameFileInFolder,
            AlreadyOnServer: alreadyOnServer,
            Uploaded: sent.Count - stillMissing.Count - refusedAsDeleted.Count,
            NotSaved: notSaved,
            DeletedOnServer: deletedOnServer.Count);
    }

    private static async Task<LocalFile> HashAsync(string path, string folder, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
        return new LocalFile(path, Path.GetRelativePath(folder, path), stream.Length, hash);
    }

    /// <summary>
    /// Asks assets/check in batches. Returns the missing hashes and the ones deleted forever on the server
    /// (not to be uploaded), each in the order they were sent.
    /// </summary>
    private static async Task<(List<string> Missing, List<string> DeletedOnServer)> CheckAsync(
        ApiSession session, IEnumerable<string> hashes, int batchSize, CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        var deleted = new List<string>();
        foreach (var batch in hashes.Chunk(batchSize))
        {
            using var response = await session.SendAsync(
                () => new HttpRequestMessage(HttpMethod.Post, "api/v1/assets/check")
                {
                    Content = JsonContent.Create(new AssetCheckRequest { Hashes = [.. batch] }),
                },
                cancellationToken);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new UploadToolException(
                    $"assets/check failed ({(int)response.StatusCode}): {await ApiSession.ReadErrorAsync(response, cancellationToken)}");
            }

            var answer = await response.Content.ReadFromJsonAsync<AssetCheckResponse>(cancellationToken)
                ?? throw new UploadToolException("assets/check sent an empty answer.");
            missing.AddRange(answer.Missing);
            deleted.AddRange(answer.DeletedOnServer);
        }

        return (missing, deleted);
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{bytes / 1024.0:0.0} KB";
}
