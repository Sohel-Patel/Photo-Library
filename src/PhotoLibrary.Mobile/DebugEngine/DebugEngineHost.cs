#if DEBUG
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using PhotoLibrary.Backup;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Fingerprints;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.DebugEngine;

// DEBUG BUILDS ONLY (task 3.7d). This whole file sits inside one #if DEBUG, the page next to it too, and the only place that
// uses them (MauiProgram) does too. The Release app has no class, no route and no code path for them, and does not even
// contain PhotoLibrary.Backup (the project reference is Debug only): the text test in PhotoLibrary.Mobile.Tests and check 3.5
// part C (the compiled Release assemblies) prove it.
//
// Why it exists: the real photo list of Android (MediaStore) and the Backup screens are task 3.8. Until then the REAL backup engine can
// only be tried on a real phone through this page: it runs BackupEngine with FolderPhoneMedia (a folder of files in the app's own private
// folder) against the server the app is logged in to, through the app's guarded HTTP chain. Check 3.7 drives it from the PC.

/// <summary>
/// Everything the Debug engine page needs: a folder of test files, the phone's list (SQLite) and the engine. One for the whole app,
/// so a run goes on while the person looks at another page, and its numbers are still there when the page is opened again.
/// </summary>
public sealed class DebugEngineHost(ServerConnection connection, ApiClient api, HttpClient http) : IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<string> _log = [];
    private readonly SemaphoreSlim _setup = new(1, 1);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private BackupStore? _store;
    private BackupEngine? _engine;
    private FolderPhoneMedia? _media;
    private CountingPhoneMedia? _counting;
    private CancellationTokenSource? _runStop;
    private Task? _running;
    private BackupProgress? _progress;
    private BackupRunResult? _result;
    private string? _lastLoggedStage;
    private long _lastLoggedAt;

    /// <summary>The page draws again when this is raised (from any thread).</summary>
    public event Action? Changed;

    public BackupPause Pause { get; } = new();

    /// <summary>What the next run backs up (command <c>choice camera|everything</c>, task 5.2c). "reset list" puts it back to everything, like the app.</summary>
    public BackupChoice Choice { get; private set; } = BackupChoice.Everything;

    public string Folder { get; } = Path.Combine(FileSystem.AppDataDirectory, "engine-test");

    public string MediaFolder => Path.Combine(Folder, "media");

    private string DatabaseFile => Path.Combine(Folder, "list.db");

    /// <summary>"3.46.1" when the native SQLite library of this phone's processor loaded and answered; the problem text otherwise.</summary>
    public string SqliteText { get; private set; } = "not tried yet";

    public bool SqliteOk { get; private set; }

    public bool IsRunning => _running is { IsCompleted: false };

    public bool IsBusy { get; private set; }

    /// <summary>How many runs were started and how many ended (the check tells "the new run ended" from "the old result is still there").</summary>
    public int RunsStarted { get; private set; }

    public int RunsEnded { get; private set; }

    public BackupProgress? Progress => Volatile.Read(ref _progress);

    public BackupRunResult? Result => Volatile.Read(ref _result);

    public string CommandResult { get; private set; } = "";

    public string HashResult { get; private set; } = "";

    /// <summary>How many commands have ended (the check waits for this number to go up).</summary>
    public int CommandsDone { get; private set; }

    /// <summary>The ids of the items that had a byte read since the counters were reset (the check proves "this file was never read").</summary>
    public IReadOnlyCollection<string> ItemsRead => _counting?.ItemsRead ?? [];

    public int FilesOpened => _counting?.ItemsRead.Count ?? 0;

    public long BytesRead => _counting?.TotalBytesRead ?? 0;

    public int ListCalls => _counting?.ListCalls ?? 0;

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

    // ---------------------------------------------------------------- set-up

    /// <summary>Loads SQLite, opens the phone's list and builds the engine (once; again after "reset list").</summary>
    public async Task EnsureReadyAsync()
    {
        await _setup.WaitAsync();
        try
        {
            if (_engine is not null)
            {
                return;
            }

            Directory.CreateDirectory(MediaFolder);

            try
            {
                await using var probe = new SqliteConnection("Data Source=:memory:");
                await probe.OpenAsync();
                await using var command = probe.CreateCommand();
                command.CommandText = "SELECT sqlite_version()";
                SqliteText = Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture) ?? "?";
                SqliteOk = true;
            }
            catch (Exception exception)
            {
                SqliteText = $"FAILED: {exception.GetType().Name}: {exception.Message}";
                SqliteOk = false;
                Note(SqliteText);
                return;
            }

            _store = await BackupStore.OpenAsync(DatabaseFile, TimeProvider.System, CancellationToken.None);
            _media = new FolderPhoneMedia(MediaFolder);
            _counting = new CountingPhoneMedia(_media);
            _engine = new BackupEngine(_counting, _store, http, new BackupEngineOptions(), Pause);
            Note($"ready: SQLite {SqliteText}, folder {Folder}");
        }
        finally
        {
            _setup.Release();
        }
    }

    // ---------------------------------------------------------------- run, stop, pause

    /// <summary>"Backup now": starts one run in the background. Does nothing while a run goes on.</summary>
    public async Task StartRunAsync()
    {
        await EnsureReadyAsync();
        if (_engine is null || IsRunning)
        {
            return;
        }

        var server = connection.Current;
        var user = await api.GetCurrentUserAsync(CancellationToken.None);
        if (server is null || user is null)
        {
            CommandResult = "not logged in: connect and log in first";
            Raise();
            return;
        }

        var target = new BackupTarget(server.ServerId.ToString("N"), user.UserName);
        _runStop = new CancellationTokenSource();
        var stop = _runStop.Token;
        var choice = Choice;
        Volatile.Write(ref _result, null);
        Volatile.Write(ref _progress, null);
        RunsStarted++;
        Note($"run started for {target.UserName}, {choice}");
        _running = Task.Run(async () =>
        {
            try
            {
                var result = await _engine.RunAsync(target, choice, new Progress<BackupProgress>(OnProgress), stop);
                Volatile.Write(ref _result, result);
                Note($"run ended: {result.Kind}: {result.Message}");
            }
            catch (Exception exception)
            {
                Volatile.Write(ref _result, new BackupRunResult(BackupRunKind.Failed, $"{exception.GetType().Name}: {exception.Message}"));
                Note($"run threw: {exception}");
            }

            RunsEnded++;
            Raise();
        });
        Raise();
    }

    public void StopRun()
    {
        _runStop?.Cancel();
        Note("stop pressed");
    }

    public void PauseRun()
    {
        Pause.Pause("paused by the check");
        Note("pause pressed");
        Raise();
    }

    public void ResumeRun()
    {
        Pause.Resume();
        Note("resume pressed");
        Raise();
    }

    private void OnProgress(BackupProgress progress)
    {
        Volatile.Write(ref _progress, progress);

        // A line in the log when the stage changes and at most every 2 seconds while the numbers move, so a check can read what happened
        // (for example "the first Uploading line after the server came back starts above 0 bytes").
        var now = _clock.ElapsedMilliseconds;
        var stage = progress.Stage.ToString();
        if (stage != _lastLoggedStage || now - _lastLoggedAt >= 2000)
        {
            _lastLoggedStage = stage;
            _lastLoggedAt = now;
            Note($"{stage} {progress.ItemNumber}/{progress.ItemCount} {progress.FileName} {progress.BytesDone}/{progress.BytesTotal} sent={progress.RunBytesSent}");
        }

        Raise();
    }

    // ---------------------------------------------------------------- "fingerprints only" (for the speed step)

    /// <summary>The page's "Fingerprints only" button: one round, as the command <c>hash 1</c>.</summary>
    public Task HashOnlyAsync() => RunCommandAsync("hash 1");

    /// <summary>
    /// <c>hash N</c>: scans the folder and makes the fingerprints of everything that has none, N times (from round 2 on the list is
    /// deleted first, so every file is read again). No server is asked. It is the speed test, and with several rounds it keeps the
    /// fingerprint thread busy for a long time while the check scrolls the photo grid.
    /// </summary>
    private async Task<string> HashAsync(int rounds)
    {
        var totalBytes = 0L;
        var files = 0;
        var watch = Stopwatch.StartNew();
        for (var round = 1; round <= rounds; round++)
        {
            if (round > 1)
            {
                await ResetListAsync();
            }

            var store = _store!;
            var media = _counting!;
            HashResult = $"hashing round {round} of {rounds}...";
            Raise();

            await PhoneScanner.ScanAsync(media, store, BackupChoice.Everything, CancellationToken.None);
            var items = (await store.ListAsync(null, includeGone: false, CancellationToken.None)).Where(i => !i.HasValidFingerprint).ToList();

            using var thread = new FingerprintThread();
            using var fingerprinter = new Fingerprinter(media, store, new FingerprintOptions
            {
                Thread = thread,
                AfterEachChunk = (bytes, _) => Volatile.Write(ref _progress, new BackupProgress(BackupStage.Fingerprinting, round, rounds, null, bytes, 0, 0, 0, null)),
            });

            var results = await fingerprinter.FingerprintAsync(items, CancellationToken.None);
            totalBytes += results.Sum(r => r.BytesRead);
            files += results.Count;
        }

        watch.Stop();
        var seconds = Math.Max(watch.Elapsed.TotalSeconds, 0.001);
        HashResult = string.Create(CultureInfo.InvariantCulture, $"hashed {files} file(s), {totalBytes} bytes in {watch.ElapsedMilliseconds} ms = {totalBytes / 1048576.0 / seconds:0.0} MB/s");
        return HashResult;
    }

    // ---------------------------------------------------------------- what the page shows

    public async Task<(BackupSummary Summary, IReadOnlyList<BackupItemInfo> Items)?> ReadListAsync()
    {
        if (_engine is null || _store is null)
        {
            return null;
        }

        var summary = await _engine.GetSummaryAsync(CancellationToken.None);
        var items = await _store.ListAsync(null, includeGone: true, CancellationToken.None);
        return (summary, items);
    }

    // ---------------------------------------------------------------- commands (typed by the check)

    /// <summary>
    /// One command line: <c>make NAME KB KIND</c> (KIND = <c>video</c>: starts like an MP4 file, anything else: no known type; the rest
    /// is made-up bytes, different for every name; real pictures are put into the folder by the check itself),
    /// <c>delete NAME</c>, <c>pending NAME on|off</c>, <c>hash N</c>, <c>reset list</c>, <c>reset media</c>, <c>counters</c>,
    /// <c>choice camera|everything</c>. NAME may have folders (<c>DCIM/Camera/a.mp4</c>): the pretend phone's folder of the item.
    /// </summary>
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
            await EnsureReadyAsync();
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
        if (words.Length == 0 || _media is null || _counting is null)
        {
            return "empty command";
        }

        switch (words[0])
        {
            case "make" when words.Length == 4:
            {
                var name = words[1];
                var kilobytes = long.Parse(words[2], CultureInfo.InvariantCulture);
                var watch = Stopwatch.StartNew();
                await Task.Run(() => MakeFile(Path.Combine(MediaFolder, name), kilobytes, words[3] == "video", name));
                return string.Create(CultureInfo.InvariantCulture, $"made {name} ({kilobytes} KB) in {watch.ElapsedMilliseconds} ms");
            }

            case "delete" when words.Length == 2:
                _media.RemoveFile(words[1]);
                return $"deleted {words[1]}";

            case "pending" when words.Length == 3:
                _media.SetPending(words[1], words[2] == "on");
                return $"{words[1]} pending={words[2] == "on"}";

            case "hash" when words.Length == 2:
                return await HashAsync(int.Parse(words[1], CultureInfo.InvariantCulture));

            case "choice" when words.Length == 2 && words[1] is "camera" or "everything":
                Choice = words[1] == "camera" ? BackupChoice.CameraOnly : BackupChoice.Everything;
                return $"choice: {Choice}";

            case "counters":
                _counting.Reset();
                return "counters reset";

            case "reset" when words.Length == 2 && words[1] == "media":
                foreach (var file in Directory.EnumerateFiles(MediaFolder, "*", SearchOption.AllDirectories))
                {
                    File.Delete(file);
                }

                return "media folder emptied";

            case "reset" when words.Length == 2 && words[1] == "list":
                await ResetListAsync();
                return "list deleted";

            default:
                return $"unknown command: {line}";
        }
    }

    private async Task ResetListAsync()
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("a run is going on");
        }

        await _setup.WaitAsync();
        try
        {
            if (_store is not null)
            {
                await _store.DisposeAsync();
            }

            _store = null;
            _engine = null;
            foreach (var file in new[] { DatabaseFile, DatabaseFile + "-wal", DatabaseFile + "-shm" })
            {
                File.Delete(file);
            }

            Volatile.Write(ref _result, null);
            Volatile.Write(ref _progress, null);
            Choice = BackupChoice.Everything;
            HashResult = "";
        }
        finally
        {
            _setup.Release();
        }

        await EnsureReadyAsync();
    }

    /// <summary>A file of made-up bytes (a seeded generator, different for every name; fast, nothing is held in memory but one buffer).</summary>
    private static void MakeFile(string path, long kilobytes, bool videoHeader, string seedText)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var random = new Random(seedText.Aggregate(17, (hash, c) => unchecked(hash * 31 + c)));
        var total = kilobytes * 1024;
        var buffer = new byte[1024 * 1024];
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024);
        var written = 0L;
        var first = true;
        while (written < total)
        {
            random.NextBytes(buffer);
            var count = (int)Math.Min(buffer.Length, total - written);
            if (first && videoHeader && count >= 24)
            {
                // "size ftyp isom": the server finds the type from the first bytes, never from the name.
                byte[] header = [0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m', 0, 0, 2, 0, (byte)'i', (byte)'s', (byte)'o', (byte)'m', (byte)'m', (byte)'p', (byte)'4', (byte)'1'];
                header.CopyTo(buffer, 0);
            }

            first = false;
            file.Write(buffer, 0, count);
            written += count;
        }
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
        _runStop?.Cancel();
        _store?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _setup.Dispose();
    }
}
#endif
