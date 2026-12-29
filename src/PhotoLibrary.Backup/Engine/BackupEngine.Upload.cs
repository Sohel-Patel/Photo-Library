using System.Globalization;

using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Engine;

/// <summary>How the work on ONE file ended. The engine acts on the twins of the file (same fingerprint) with the same word.</summary>
internal enum UploadOutcome
{
    /// <summary>The server has the file (checked).</summary>
    Confirmed,

    /// <summary>The server has this fingerprint on its "deleted forever" list.</summary>
    DeletedOnServer,

    /// <summary>The server said 413: larger than it accepts.</summary>
    TooBig,

    /// <summary>Three tries went wrong: not accepted for now.</summary>
    NotAccepted,

    /// <summary>Left for the next run: it does not fit in the room that is left, or the server takes no uploads.</summary>
    NoRoom,

    /// <summary>The file changed on the phone while it was sent. The scan made it New again; it gets a new fingerprint (not a try).</summary>
    FileChanged,

    /// <summary>The row is not what the run expected any more (gone, changed, moved out of the backup choice). Nothing to do.</summary>
    Skipped,
}

// Sending one file: start (or go on), the pieces, and the check that the server really kept it.
public sealed partial class BackupEngine
{
    // How one attempt ended: a final outcome, "try again" (a try was used) or "start the attempt again" (not a try).
    private readonly record struct Attempt(UploadOutcome? Outcome, string? Problem, bool StartOver, bool Unreadable = false)
    {
        public static Attempt Done(UploadOutcome outcome) => new(outcome, null, false);

        public static Attempt Failed(string problem) => new(null, problem, false);

        public static Attempt Restart() => new(null, null, true);

        /// <summary>The phone would not give the file to read (see <see cref="BackupEngine.NoteUnreadableAsync"/>).</summary>
        public static Attempt CouldNotRead(string problem) => new(null, problem, false, Unreadable: true);
    }

    /// <summary>
    /// Sends one file and checks that the server has it. A problem with the file itself counts as a try; at three tries it is
    /// "not accepted" (never permanent: another chance after 24 hours, or with "Try again"). A server that is off, a cut connection
    /// and a pause are NOT tries.
    /// </summary>
    private async Task<UploadOutcome> UploadItemAsync(RunState run, BackupItemInfo first, CancellationToken ct)
    {
        var itemId = first.ItemId;
        var restarts = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (run.UploadsClosedReason is not null)
            {
                return UploadOutcome.NoRoom;
            }

            await RefreshStatusIfDueAsync(run, ct);
            if (run.UploadsClosedReason is not null)
            {
                return UploadOutcome.NoRoom;
            }

            var item = await _store.GetAsync(itemId, ct);
            if (item is null || item.IsGone || item.IsOutsideChoice || !item.HasValidFingerprint
                || item.State is not (BackupItemState.Hashed or BackupItemState.Uploading))
            {
                return UploadOutcome.Skipped;
            }

            var attempt = await AttemptAsync(run, item, ct);
            if (attempt.Outcome is { } outcome)
            {
                if (outcome == UploadOutcome.Confirmed)
                {
                    run.FilesSinceStatus++;
                }

                return outcome;
            }

            if (attempt.StartOver)
            {
                // The server lost the half upload (expired, cleaned up): start a new one. Not a try, but not for ever.
                if (++restarts <= 3)
                {
                    continue;
                }

                attempt = Attempt.Failed("The server keeps losing the upload.");
            }

            // One try went wrong. Several DIFFERENT files in a row that the phone will not give is not about the files: the run ends.
            if (attempt.Unreadable)
            {
                await NoteUnreadableAsync(run, itemId, ct);
            }

            var tries = await _store.AddTryAsync(itemId, attempt.Problem ?? "The upload did not work.", ct);
            if (attempt.Unreadable)
            {
                run.UnreadableTriedItems.Add(itemId);
            }

            var current = await _store.GetAsync(itemId, ct); // the attempt may have started an upload since the row was read
            await TryDeleteUploadAsync(run, current?.UploadPath, ct);
            await _store.DropUploadAsync(itemId, ct);
            if (tries >= _options.MaxTries)
            {
                await _store.MarkNotAcceptedAsync(itemId, NotAcceptedReason.Refused, ct);
                return UploadOutcome.NotAccepted;
            }
        }
    }

    private async Task<Attempt> AttemptAsync(RunState run, BackupItemInfo item, CancellationToken ct)
    {
        var path = item.UploadPath;

        // A. Start the upload (unless one is already on the server: then HEAD in the loop below says where it is).
        if (path is null)
        {
            if (item.SizeBytes > Interlocked.Read(ref run.RoomLeft))
            {
                run.RoomSkipped = true;
                run.RoomReason ??= RoomSentence(run, item);
                return Attempt.Done(UploadOutcome.NoRoom);
            }

            SetStage(run, BackupStage.Uploading, item.FileName, item.SizeBytes);
            var created = await CallAsync(
                run,
                () => _tus.CreateAsync(new TusNewUpload(item.SizeBytes, item.FileName, item.Sha256!, item.UploadDateMs), ct),
                ct);

            if (!created.Ok)
            {
                switch (created.Problem)
                {
                    case ServerProblem.Conflict:
                        // "Already have" or "deleted forever": the server's check says which, not the words of the answer.
                        return await SettleByCheckAsync(run, item, sentByThisPhone: false, created.Message, ct);
                    case ServerProblem.TooBig:
                        await _store.MarkTooBigAsync(item.ItemId, ct);
                        return Attempt.Done(UploadOutcome.TooBig);
                    case ServerProblem.NoRoom:
                        await NoteNoRoomAsync(run, item, created.Message, ct);
                        return Attempt.Done(UploadOutcome.NoRoom);
                    default:
                        return Attempt.Failed($"The server did not take the file: {created.Message ?? created.Problem.ToString()}");
                }
            }

            path = created.Value!;
            await _store.MarkUploadingAsync(item.ItemId, path, 0, ct);
        }

        // B. Ask where the server is, send what is missing, and check. Round and round until it ends.
        var failuresWithoutProgress = 0;
        var resumes = 0; // "the server has fewer bytes than I sent" after a send that looked complete: a server that keeps doing that must not loop for ever
        DateTimeOffset? lockedSince = null; // since when the server answers 423 ("busy with an earlier request"), null when it does not
        long? lastSeenOffset = null; // what HEAD said last time: more bytes now is progress, also when the answer of the piece was lost
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var head = await CallAsync(run, () => _tus.GetOffsetAsync(path, ct), ct);
            if (head.Problem == ServerProblem.NotFound)
            {
                // Finished and removed (the app died before it confirmed), or expired. The check says which.
                return await SettleByCheckAsync(run, item, sentByThisPhone: true, "The server lost the half upload.", ct);
            }

            if (head.Problem == ServerProblem.Locked)
            {
                // The server still holds the upload for an earlier request that was cut (Wi-Fi off and on): it lets go after a while. The
                // upload is fine; wait and ask again. Never a try, never a new upload.
                lockedSince ??= _time.GetUtcNow();
                if (!await WaitWhileLockedAsync(run, lockedSince.Value, ct))
                {
                    return Attempt.Failed("The server kept the upload locked for too long.");
                }

                continue;
            }

            lockedSince = null;

            if (!head.Ok)
            {
                return Attempt.Failed($"The server did not say how far the upload is: {head.Message ?? head.Problem.ToString()}");
            }

            var offset = head.Value!.Offset;
            if (offset > item.SizeBytes)
            {
                return Attempt.Failed("The server has more bytes than the file has.");
            }

            // The server has more than last time: the link is slow or cut now and then, but the upload goes forward (gate 3.9c). Only a
            // connection that keeps failing WITHOUT progress ends the run (as "the server keeps failing", never as a try).
            if (lastSeenOffset is { } seen && offset > seen)
            {
                failuresWithoutProgress = 0;
            }

            lastSeenOffset = offset;

            if (offset == item.SizeBytes)
            {
                var done = await ConfirmUploadAsync(run, item, path, ct);
                if (!done.Resume)
                {
                    return done.Attempt;
                }

                if (++resumes > MaxResumes)
                {
                    return TooManyResumes();
                }

                continue;
            }

            await _store.SaveOffsetAsync(item.ItemId, offset, ct);
            SetStage(run, BackupStage.Uploading, item.FileName, item.SizeBytes, bytesDone: offset); // ONE update: a report must never show 0 for a resumed upload

            // The piece on its way is cancelled at once by a pause: that is not a failure (the loop asks HEAD, which waits for Resume).
            await GateAsync(run, ct);
            var handed = offset;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _pause.PauseToken);
            TusSendResult sent;
            try
            {
                sent = await _tus.SendAsync(
                    path,
                    offset,
                    item.SizeBytes,
                    (from, token) => _media.OpenReadAsync(item.ItemId, from, token),
                    total => OnBytesHanded(run, item, total, ref handed),
                    linked.Token);
            }
            catch (OperationCanceledException)
            {
                // Stop or Pause. What the server has is at least the whole pieces that were answered; HEAD tells the rest.
                await _store.SaveOffsetAsync(item.ItemId, WholePiecesBefore(offset, Volatile.Read(ref handed)), CancellationToken.None);
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                continue;
            }

            if (sent.ConfirmedOffset > offset)
            {
                failuresWithoutProgress = 0;
                NoteReadable(run);
                await _store.SaveOffsetAsync(item.ItemId, sent.ConfirmedOffset, ct);
            }

            if (sent.Ok)
            {
                // All bytes are on the server. It does NOT mean the server kept the file: it hashes and checks it inside the last piece.
                var done = await ConfirmUploadAsync(run, item, path, ct);
                if (!done.Resume)
                {
                    return done.Attempt;
                }

                if (++resumes > MaxResumes)
                {
                    return TooManyResumes();
                }

                continue;
            }

            switch (sent.Problem)
            {
                case ServerProblem.CannotReach or ServerProblem.ServerError or ServerProblem.OffsetChanged:
                    if (++failuresWithoutProgress > _options.MaxServerFailuresInARow)
                    {
                        throw new RunEndedException(new BackupRunResult(
                            BackupRunKind.ServerOff, "The connection to the server keeps breaking, so the backup stopped. Try again later."));
                    }

                    var lastPiece = item.SizeBytes - sent.ConfirmedOffset <= _options.Remote.PieceSizeBytes;
                    if (sent.Problem != ServerProblem.OffsetChanged)
                    {
                        // A cut or a silence on the LAST piece may only mean "the server was still saving the file": ask first.
                        // When the server has fewer bytes, the rest is sent again. That is the NETWORK failing, not the server refusing the
                        // file: it is never counted as a resume or a try (gate 3.9c); failuresWithoutProgress above ends a link that never moves.
                        if (lastPiece)
                        {
                            await WaitForServerAsync(run, ct);
                            var done = await ConfirmUploadAsync(run, item, path, ct);
                            if (!done.Resume)
                            {
                                return done.Attempt;
                            }

                            continue;
                        }

                        await WaitForServerAsync(run, ct);
                    }

                    continue; // HEAD says where the server is

                case ServerProblem.Locked:
                    // A piece was answered 423: the same as a locked HEAD. HEAD (at the top of the loop) says where the server is.
                    lockedSince ??= _time.GetUtcNow();
                if (!await WaitWhileLockedAsync(run, lockedSince.Value, ct))
                    {
                        return Attempt.Failed("The server kept the upload locked for too long.");
                    }

                    continue;

                case ServerProblem.LoginEnded:
                    throw new RunEndedException(new BackupRunResult(
                        BackupRunKind.LoginEnded, "You are logged out. Log in again to go on with the backup."));

                case ServerProblem.TooBig:
                    await _store.MarkTooBigAsync(item.ItemId, ct);
                    return Attempt.Done(UploadOutcome.TooBig);

                case ServerProblem.NoRoom:
                    await NoteNoRoomAsync(run, item, sent.Message, ct);
                    return Attempt.Done(UploadOutcome.NoRoom);

                case ServerProblem.LocalFile:
                    return Attempt.CouldNotRead($"The phone would not give the file to read: {sent.Message}");

                default:
                    return Attempt.Failed($"The server did not take the file: {sent.Message ?? sent.Problem.ToString()}");
            }
        }
    }

    /// <summary>
    /// The server answered 423 (still busy with an earlier, cut request for this upload). Waits a few seconds (gate 4.3). False: it has been
    /// locked for longer than <see cref="BackupEngineOptions.UploadLockedWaitLimit"/>; the caller counts one try.
    /// </summary>
    private async Task<bool> WaitWhileLockedAsync(RunState run, DateTimeOffset since, CancellationToken ct)
    {
        if (_time.GetUtcNow() - since >= _options.UploadLockedWaitLimit)
        {
            return false;
        }

        await GateAsync(run, ct);
        run.Progress.Update(p => p with { Stage = BackupStage.WaitingForServer, Reason = null }); // the next HEAD and piece put "Uploading" back
        await Task.Delay(_options.UploadLockedRetryInterval, _time, ct);
        return true;
    }

    private void OnBytesHanded(RunState run, BackupItemInfo item, long total, ref long handed)
    {
        var before = Interlocked.Exchange(ref handed, total);
        var delta = total - before;
        if (delta > 0)
        {
            Interlocked.Add(ref run.BytesSent, delta);
            Interlocked.Add(ref run.RoomLeft, -delta);
            Interlocked.Add(ref run.BytesSinceStatus, delta);
        }

        run.Progress.Update(p => p with { BytesDone = total, BytesTotal = item.SizeBytes, RunBytesSent = Volatile.Read(ref run.BytesSent) });
    }

    // The pieces are counted from where this send started. A piece is only started after the one before was ANSWERED, so every piece
    // before the one that was on its way is surely on the server. (The piece on its way may be fully handed over and still unanswered:
    // that is why one byte is taken off before counting whole pieces.)
    private long WholePiecesBefore(long startOffset, long handedOffset)
    {
        var piece = _options.Remote.PieceSizeBytes;
        var inCurrentOrLater = Math.Max(0, handedOffset - startOffset - 1);
        return startOffset + (inCurrentOrLater / piece * piece);
    }

    // ---------------------------------------------------------------- "does the server have it?"

    /// <summary>
    /// What a 409 (or a half upload the server no longer has) means: asks the check. Deleted forever, or already there, or it does not
    /// have it. The last one is a try for a 409 (the server contradicts itself) and a new upload for a lost half upload.
    /// </summary>
    private async Task<Attempt> SettleByCheckAsync(RunState run, BackupItemInfo item, bool sentByThisPhone, string? words, CancellationToken ct)
    {
        SetStage(run, BackupStage.Confirming, item.FileName, item.SizeBytes);
        var check = await CallAsync(run, () => _server.CheckAsync([item.Sha256!], ct), ct);
        if (!check.Ok)
        {
            return Attempt.Failed($"The server could not say whether it has the file: {check.Message ?? check.Problem.ToString()}");
        }

        if (check.Value!.DeletedOnServer.Contains(item.Sha256!))
        {
            await _store.MarkDeletedOnServerAsync(item.ItemId, ct);
            return Attempt.Done(UploadOutcome.DeletedOnServer);
        }

        if (!check.Value.Missing.Contains(item.Sha256!))
        {
            await _store.MarkConfirmedAsync(item.ItemId, sentByThisPhone, ct);
            run.Confirmed++;
            if (sentByThisPhone)
            {
                run.Uploaded++;
            }

            return Attempt.Done(UploadOutcome.Confirmed);
        }

        if (sentByThisPhone)
        {
            // The server lost the half upload (it expired, or was cleaned up) and does not have the file: forget the address, start a new upload.
            await _store.DropUploadAsync(item.ItemId, ct);
            return Attempt.Restart();
        }

        return Attempt.Failed(words ?? "The server said it has the file, but it does not.");
    }

    private const int MaxResumes = 10;

    // The server said "all bytes are here" (204 to the last piece, or HEAD) and then, more than MaxResumes times, that it has fewer: the SERVER
    // contradicts itself. That is a try with its own words (before gate 3.9c it was an empty "The upload did not work.").
    private static Attempt TooManyResumes() =>
        Attempt.Failed("The server said several times that it had the whole file, and then that it had less.");

    private readonly record struct Settled(Attempt Attempt, bool Resume);

    /// <summary>
    /// All bytes are on the server (or the last piece got no answer). Asks the check; then HEAD. This is where a TIMED-OUT last piece
    /// is sorted out: the server may have been saving the file, so a missing answer is NOT a failure and NOT a try by itself.
    /// <list type="bullet">
    /// <item>The check says it has the file: confirmed.</item>
    /// <item>HEAD says it has fewer bytes: send the rest.</item>
    /// <item>HEAD says 404 (the upload is over) and the check says missing: the server did not keep the file. A try (or a changed file).</item>
    /// <item>HEAD says "all bytes are here" but no file yet: the server may still be saving it. Look again for about a minute, then it is a try.</item>
    /// </list>
    /// </summary>
    private async Task<Settled> ConfirmUploadAsync(RunState run, BackupItemInfo item, string path, CancellationToken ct)
    {
        SetStage(run, BackupStage.Confirming, item.FileName, item.SizeBytes);
        var started = _time.GetUtcNow();

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var check = await CallAsync(run, () => _server.CheckAsync([item.Sha256!], ct), ct);
            if (!check.Ok)
            {
                return new Settled(Attempt.Failed($"The server could not say whether it has the file: {check.Message ?? check.Problem.ToString()}"), false);
            }

            if (check.Value!.DeletedOnServer.Contains(item.Sha256!))
            {
                await _store.MarkDeletedOnServerAsync(item.ItemId, ct);
                return new Settled(Attempt.Done(UploadOutcome.DeletedOnServer), false);
            }

            if (!check.Value.Missing.Contains(item.Sha256!))
            {
                await _store.MarkConfirmedAsync(item.ItemId, true, ct);
                run.Confirmed++;
                run.Uploaded++;
                return new Settled(Attempt.Done(UploadOutcome.Confirmed), false);
            }

            var head = await CallAsync(run, () => _tus.GetOffsetAsync(path, ct), ct);
            if (head.Ok && head.Value!.Offset < item.SizeBytes)
            {
                return new Settled(default, true);
            }

            var finished = head.Problem == ServerProblem.NotFound;
            var windowOver = _time.GetUtcNow() - started >= _options.ConfirmWindow;
            if (finished || windowOver || !head.Ok)
            {
                return new Settled(await MissingAfterUploadAsync(run, item, ct), false);
            }

            var remaining = _options.ConfirmWindow - (_time.GetUtcNow() - started);
            await Task.Delay(remaining < _options.ConfirmPollInterval ? remaining : _options.ConfirmPollInterval, _time, ct);
        }
    }

    // The server has all the bytes (or finished with the upload) but not the file. Did the file change on the phone while it was sent?
    // Then the bytes do not match the fingerprint: it is new, not a try. Otherwise the server refused it (wrong type, ...): a try.
    private async Task<Attempt> MissingAfterUploadAsync(RunState run, BackupItemInfo item, CancellationToken ct)
    {
        var scan = await PhoneScanner.ScanAsync(_media, _store, run.Choice, ct);
        run.Scan = scan;
        await DropAbandonedUploadsAsync(run, scan.AbandonedUploads, ct);

        var now = await _store.GetAsync(item.ItemId, ct);
        if (now is { IsOutsideChoice: true })
        {
            return Attempt.Done(UploadOutcome.Skipped); // moved out of the camera folder while it was sent: not a try
        }

        if (now is null || now.IsGone || !now.HasValidFingerprint)
        {
            return Attempt.Done(UploadOutcome.FileChanged);
        }

        return Attempt.Failed("The server did not keep the file. It may not be a photo or video the server understands.");
    }
}
