using System.Globalization;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Fingerprints;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Engine;

/// <summary>
/// The backup of the phone: one <see cref="RunAsync"/> is one "Backup now". It reads the phone's list, makes fingerprints, asks the
/// server which files it has (batches, newest first), sends the missing ones (resuming from the offset the server has) and only counts
/// a file as backed up when the server says it has it.
/// <para>
/// <b>Stop</b> is the cancellation token of <see cref="RunAsync"/>; <b>Pause</b> is the <see cref="BackupPause"/> given to the
/// constructor. The list on disk is correct at every moment, so a stop, a crash or a dead battery loses nothing.
/// </para>
/// <para>
/// The <see cref="HttpClient"/> is given: in the app it is the guarded chain (address, token, refresh, home network, server identity),
/// so the engine never sees a token or an address. The engine compares the server's <c>ServerId</c> with the target itself.
/// </para>
/// </summary>
public sealed partial class BackupEngine
{
    private readonly IPhoneMedia _media;
    private readonly BackupStore _store;
    private readonly BackupServerClient _server;
    private readonly TusClient _tus;
    private readonly BackupEngineOptions _options;
    private readonly BackupPause _pause;
    private readonly TimeProvider _time;
    private int _running;

    public BackupEngine(
        IPhoneMedia media,
        BackupStore store,
        HttpClient http,
        BackupEngineOptions? options = null,
        BackupPause? pause = null)
    {
        _media = media;
        _store = store;
        _options = options ?? new BackupEngineOptions();
        _pause = pause ?? new BackupPause();
        _time = _options.Remote.Time;
        _server = new BackupServerClient(http, _options.Remote);
        _tus = new TusClient(http, _options.Remote);
    }

    /// <summary>True while a run goes on (in this process).</summary>
    public bool IsRunning => Volatile.Read(ref _running) != 0;

    /// <summary>
    /// One "Backup now". Only one run at a time: a second call answers <see cref="BackupRunKind.AlreadyRunning"/> at once.
    /// Cancel <paramref name="cancellationToken"/> to Stop: the run ends as <see cref="BackupRunKind.Stopped"/> (it does not throw).
    /// </summary>
    /// <param name="choice">What is backed up (task 5.2). Items outside it are left alone: not read, not sent, and nothing is deleted anywhere.</param>
    /// <param name="limits">How patient the run is (task 5.3b). Null: "Backup now", with the times of <see cref="BackupEngineOptions"/>.</param>
    public async Task<BackupRunResult> RunAsync(
        BackupTarget target, BackupChoice choice, IProgress<BackupProgress>? progress, CancellationToken cancellationToken, RunLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return new BackupRunResult(BackupRunKind.AlreadyRunning, "A backup is already running.");
        }

        try
        {
            limits ??= new RunLimits(RunStarter.ByHand, _options.ServerWaitLimit, _options.PauseWaitLimit);
            return await RunOnceAsync(target, choice, limits, progress, cancellationToken);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<BackupRunResult> RunOnceAsync(
        BackupTarget target, BackupChoice choice, RunLimits limits, IProgress<BackupProgress>? progress, CancellationToken stopToken)
    {
        using var reporter = new ProgressReporter(progress, _time, _options.ProgressInterval);
        var run = new RunState(target, choice, limits, reporter);

        // The end of the run's time stops it in the same clean way as Stop.
        using var timeIsUp = new CancellationTokenSource(limits.Time ?? Timeout.InfiniteTimeSpan, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stopToken, timeIsUp.Token);
        var cancellationToken = either.Token;

        // Written down even when the person pressed Stop a moment ago: every run leaves a line in the record.
        run.RunId = await _store.BeginRunAsync(target, CancellationToken.None, limits.StartedBy);

        var ownThread = _options.FingerprintThread is null ? new FingerprintThread() : null;
        run.Fingerprinter = new Fingerprinter(_media, _store, new FingerprintOptions
        {
            Thread = _options.FingerprintThread ?? ownThread,
            AfterEachChunk = (bytes, _) => reporter.Update(p => p with { BytesDone = bytes }),
        });

        BackupRunResult result;
        try
        {
            result = await ExecuteAsync(run, cancellationToken);
        }
        catch (RunEndedException ended)
        {
            result = ended.Result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result = Cancelled(limits);
        }
        catch (Exception exception)
        {
            await _store.EndRunAsync(run.RunId, nameof(BackupRunKind.Failed), exception.Message, run.Confirmed, run.Uploaded, run.BytesSent, CancellationToken.None);
            throw;
        }
        finally
        {
            run.Fingerprinter.Dispose();
            ownThread?.Dispose();
        }

        result = result with { ItemsConfirmed = run.Confirmed, ItemsUploaded = run.Uploaded, BytesSent = run.BytesSent };
        await _store.EndRunAsync(run.RunId, result.Kind.ToString(), result.Message, run.Confirmed, run.Uploaded, run.BytesSent, CancellationToken.None);
        return result;
    }

    private async Task<BackupRunResult> ExecuteAsync(RunState run, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // 1. Ready? Without the original files a backup would be a backup of changed copies.
        if (!_media.ReadsOriginals)
        {
            return End(BackupRunKind.MediaNotAllowed, "The phone does not give the original photos and videos yet, so nothing is backed up. Allow the photo access (including the location) first.");
        }

        // 2. Is it the right server? Compared BEFORE anything on the phone's list is touched.
        SetStage(run, BackupStage.Checking);
        var info = await CallAsync(run, () => _server.GetInfoAsync(ct), ct);
        if (!info.Ok)
        {
            throw EndedBecause(run, info, "The server did not give its name");
        }

        EnsureSameServer(run, info.Value!.ServerId);
        await _store.BindTargetAsync(run.Target, ct);
        await ReadStatusAsync(run, ct);

        // 3. Scan the phone.
        SetStage(run, BackupStage.Scanning);
        var scan = await PhoneScanner.ScanAsync(_media, _store, run.Choice, ct);
        run.Scan = scan;
        await _store.SetPendingSkippedAsync(scan.PendingSkipped, ct);
        await DropAbandonedUploadsAsync(run, scan.AbandonedUploads, ct);
        await PrepareItemsAsync(run, ct);

        // 4. Batches of what the server's check takes, newest first.
        var items = await _store.ListAsync(null, includeGone: false, ct);
        var work = items.Where(i => TakesPart(run, i)).Select(i => i.ItemId).ToList();
        var batchSize = Math.Max(1, run.Status.MaxHashesPerCheck);
        var batches = work.Chunk(batchSize).ToList();
        run.WorkTotal = work.Count;

        for (var number = 0; number < batches.Count; number++)
        {
            ct.ThrowIfCancellationRequested();
            run.WorkBefore = number * batchSize;
            run.Progress.Update(p => p with { ItemNumber = number + 1, ItemCount = batches.Count });
            await ProcessBatchAsync(run, batches[number], allowSecondPass: true, ct);
        }

        // 5. The end.
        return await FinishAsync(run, ct);
    }

    private async Task<BackupRunResult> FinishAsync(RunState run, CancellationToken ct)
    {
        if (run.Scan.NothingInChoice)
        {
            // "Backup complete" would hide that no camera photo is safe: maybe this phone's camera saves to a folder the rule does not know.
            return End(BackupRunKind.NothingInChoice, BackupRunResult.NoCameraPhotos);
        }

        var items = await _store.ListAsync(null, includeGone: false, ct);
        var waiting = items.Count(i =>
            !run.PendingIds.Contains(i.ItemId)
            && i.State is BackupItemState.New or BackupItemState.Hashed or BackupItemState.Uploading);

        var notAccepted = items.Count(i => i.State == BackupItemState.NotAccepted);
        if (waiting == 0)
        {
            var pendingNote = run.PendingIds.Count > 0
                ? string.Create(CultureInfo.InvariantCulture, $" {run.PendingIds.Count} items are still being written and will be taken next time.")
                : "";

            // Everything that could be sent was sent: Complete. But items the server did not take are said, not hidden (gate 3.9c).
            var sentence = notAccepted > 0 ? BackupRunResult.FinishedWithNotAccepted(notAccepted) + "." : "Backup complete.";
            return new BackupRunResult(BackupRunKind.Complete, sentence + pendingNote, ItemsNotAccepted: notAccepted);
        }

        if (run.UploadsClosedReason is not null || run.RoomSkipped)
        {
            var reason = run.UploadsClosedReason ?? run.RoomReason ?? "The server has no more room.";
            return new BackupRunResult(BackupRunKind.ServerFull, reason, ItemsNotBackedUp: waiting, Reason: reason);
        }

        return new BackupRunResult(
            BackupRunKind.NotComplete,
            string.Create(CultureInfo.InvariantCulture, $"{waiting} items are not backed up yet."),
            ItemsNotBackedUp: waiting);
    }

    // An item the run works on: not one the phone is still writing, not one that is too big or of a type the server does not take.
    private static bool TakesPart(RunState run, BackupItemInfo item) =>
        !run.PendingIds.Contains(item.ItemId)
        && item.State != BackupItemState.TooBig
        && !(item.State == BackupItemState.NotAccepted && item.NotAcceptedReason == NotAcceptedReason.Type);

    /// <summary>The result of a run that was cancelled: "stopped", or for an automatic run that nobody stopped on purpose, "goes on later".</summary>
    internal static BackupRunResult Cancelled(RunLimits? limits) =>
        limits is { StartedBy: RunStarter.Automatic } && limits.StoppedByPerson?.Invoke() != true
            ? new BackupRunResult(BackupRunKind.TimeIsUp, BackupTexts.GoesOnLater)
            : new BackupRunResult(BackupRunKind.Stopped, BackupTexts.Stopped);

    private static BackupRunResult End(BackupRunKind kind, string message) => new(kind, message);

    private void SetStage(RunState run, BackupStage stage, string? fileName = null, long bytesTotal = 0, long bytesDone = 0) =>
        run.Progress.Update(p => p with
        {
            Stage = stage,
            FileName = fileName,
            BytesDone = bytesDone,
            BytesTotal = bytesTotal,
            Reason = null,
        });
}
