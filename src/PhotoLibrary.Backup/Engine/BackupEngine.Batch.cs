using PhotoLibrary.Backup.Fingerprints;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Engine;

// One batch: fingerprints, then the server's check for the WHOLE batch, then the uploads of what is missing.
public sealed partial class BackupEngine
{
    /// <summary>
    /// Works out again, from this run's <c>server/status</c>, what the server will not take: too big (the limit may have grown), a type
    /// it does not accept (it may have learned one), and the second chance of an item that was refused three times 24 hours ago.
    /// Items the server already has (Confirmed, DeletedOnServer) are left to the check.
    /// </summary>
    private async Task PrepareItemsAsync(RunState run, CancellationToken ct)
    {
        foreach (var item in await _store.ListAsync(null, includeGone: false, ct))
        {
            ct.ThrowIfCancellationRequested();
            if (run.PendingIds.Contains(item.ItemId)
                || item.State is BackupItemState.Confirmed or BackupItemState.DeletedOnServer)
            {
                continue;
            }

            await ApplyServerRulesAsync(run, item, ct);
        }
    }

    /// <summary>
    /// Sets TooBig / NotAccepted (Type) on an item the server will not take, and brings back one that it takes now (and an item whose
    /// 24 hours after "refused" have passed). Returns true when the item is blocked (it is not uploaded).
    /// </summary>
    private async Task<bool> ApplyServerRulesAsync(RunState run, BackupItemInfo item, CancellationToken ct)
    {
        if (run.Status.MaxUploadSizeBytes > 0 && item.SizeBytes > run.Status.MaxUploadSizeBytes)
        {
            if (item.State != BackupItemState.TooBig)
            {
                await TryDeleteUploadAsync(run, item.UploadPath, ct);
                await _store.MarkTooBigAsync(item.ItemId, ct);
            }

            return true;
        }

        if (!run.AcceptedTypes.Contains(item.MimeType))
        {
            if (!(item.State == BackupItemState.NotAccepted && item.NotAcceptedReason == NotAcceptedReason.Type))
            {
                await TryDeleteUploadAsync(run, item.UploadPath, ct);
                await _store.MarkNotAcceptedAsync(item.ItemId, NotAcceptedReason.Type, ct);
            }

            return true;
        }

        var comesBack = item.State == BackupItemState.TooBig
            || (item.State == BackupItemState.NotAccepted && item.NotAcceptedReason == NotAcceptedReason.Type)
            || (item.State == BackupItemState.NotAccepted
                && item.NotAcceptedReason == NotAcceptedReason.Refused
                && item.NotAcceptedAtUtc is { } at
                && _time.GetUtcNow() - at >= _options.RefusedRetryAfter);
        if (comesBack)
        {
            await _store.MarkHashedAsync(item.ItemId, ct);
        }

        return false;
    }

    private async Task ProcessBatchAsync(RunState run, IReadOnlyList<string> ids, bool allowSecondPass, CancellationToken ct)
    {
        // 1. Fingerprints: only items without a valid one (a second run reads no file at all).
        var items = await ReloadAsync(ids, ct);
        var toHash = items.Where(i => !i.HasValidFingerprint).ToList();
        for (var n = 0; n < toHash.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            var item = toHash[n];
            var number = n + 1;
            run.Progress.Update(p => p with
            {
                Stage = BackupStage.Fingerprinting,
                ItemNumber = number,
                ItemCount = toHash.Count,
                FileName = item.FileName,
                BytesDone = 0,
                BytesTotal = item.SizeBytes,
                Reason = null,
            });
            var fingerprint = await run.Fingerprinter.FingerprintAsync(item, ct);
            if (fingerprint.Outcome == FingerprintOutcome.Unreadable)
            {
                await NoteUnreadableAsync(run, item.ItemId, ct);
            }
            else if (fingerprint.Outcome == FingerprintOutcome.Computed)
            {
                NoteReadable(run);
            }
        }

        // 2. The check for the WHOLE batch, confirmed items too: the server is the one source of truth.
        items = await ReloadAsync(ids, ct);
        var known = items.Where(i => i.HasValidFingerprint).ToList();
        if (known.Count == 0)
        {
            return;
        }

        SetStage(run, BackupStage.Checking);
        var hashes = known.Select(i => i.Sha256!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var check = await CallAsync(run, () => _server.CheckAsync(hashes, ct), ct);
        if (!check.Ok)
        {
            throw EndedBecause(run, check, "The server could not say which photos it has");
        }

        var toUpload = new List<BackupItemInfo>();
        foreach (var item in known)
        {
            var sha = item.Sha256!;
            if (check.Value!.DeletedOnServer.Contains(sha))
            {
                if (item.State != BackupItemState.DeletedOnServer)
                {
                    await _store.MarkDeletedOnServerAsync(item.ItemId, ct);
                }

                continue;
            }

            if (!check.Value.Missing.Contains(sha))
            {
                if (item.State != BackupItemState.Confirmed)
                {
                    // The phone sent the bytes only when its own upload was on the way; otherwise the server already had the file.
                    await _store.MarkConfirmedAsync(item.ItemId, item.State == BackupItemState.Uploading && item.UploadPath is not null, ct);
                    run.Confirmed++;
                }

                continue;
            }

            // The server does not have it.
            switch (item.State)
            {
                case BackupItemState.Confirmed or BackupItemState.DeletedOnServer:
                    // The server lost it (or the person made it forget the deletion): it goes up again, if the server takes it.
                    await _store.MarkHashedAsync(item.ItemId, ct);
                    if (!await ApplyServerRulesAsync(run, item, ct))
                    {
                        toUpload.Add((await _store.GetAsync(item.ItemId, ct))!);
                    }

                    break;

                case BackupItemState.Hashed or BackupItemState.Uploading:
                    toUpload.Add(item);
                    break;

                default:
                    // NotAccepted (refused, waiting for its second chance): not uploaded now.
                    break;
            }
        }

        // 3. Uploads, one at a time. The same fingerprint twice (a camera photo and its copy) is sent ONCE: the other one is confirmed with it.
        var changed = new List<string>();
        var groups = toUpload.GroupBy(i => i.Sha256!, StringComparer.OrdinalIgnoreCase).ToList();

        // "Sending 5 of 669": the place among ALL the items of the run, not among this batch of 500 (the owner's note of task 3.9b).
        // The items of earlier batches and the ones this batch needs no upload for count as done. The small second pass keeps its own count.
        var doneBefore = allowSecondPass ? run.WorkBefore + (ids.Count - toUpload.Count) : 0;
        var sentInBatch = 0;
        for (var n = 0; n < groups.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            if (run.UploadsClosedReason is not null)
            {
                break;
            }

            var group = groups[n].ToList();
            var number = SendingNumber.Of(doneBefore + sentInBatch + 1, allowSecondPass ? run.WorkTotal : groups.Count);
            sentInBatch += group.Count;
            run.Progress.Update(p => p with { ItemNumber = number.Number, ItemCount = number.Total });

            var outcome = await UploadItemAsync(run, group[0], ct);
            await ApplyToTwinsAsync(run, outcome, group.Skip(1), ct);
            if (outcome == UploadOutcome.FileChanged)
            {
                changed.Add(group[0].ItemId);
            }
        }

        // A file that changed during its upload was fingerprinted again by the scan: one more round for those (not a try).
        if (allowSecondPass && changed.Count > 0 && run.UploadsClosedReason is null)
        {
            await ProcessBatchAsync(run, changed, allowSecondPass: false, ct);
        }
    }

    // The twins of an uploaded item have the same bytes, so what the server said about one is true for the others.
    private async Task ApplyToTwinsAsync(RunState run, UploadOutcome outcome, IEnumerable<BackupItemInfo> twins, CancellationToken ct)
    {
        foreach (var twin in twins)
        {
            switch (outcome)
            {
                case UploadOutcome.Confirmed:
                    await _store.MarkConfirmedAsync(twin.ItemId, false, ct);
                    run.Confirmed++;
                    break;
                case UploadOutcome.DeletedOnServer:
                    await _store.MarkDeletedOnServerAsync(twin.ItemId, ct);
                    break;
                case UploadOutcome.TooBig:
                    await _store.MarkTooBigAsync(twin.ItemId, ct);
                    break;
                case UploadOutcome.NotAccepted:
                    await _store.MarkNotAcceptedAsync(twin.ItemId, NotAcceptedReason.Refused, ct);
                    break;
            }
        }
    }

    private async Task<List<BackupItemInfo>> ReloadAsync(IEnumerable<string> ids, CancellationToken ct)
    {
        var list = new List<BackupItemInfo>();
        foreach (var id in ids)
        {
            var item = await _store.GetAsync(id, ct);
            if (item is { IsGone: false, IsOutsideChoice: false } && !IsBlocked(item))
            {
                list.Add(item);
            }
        }

        return list;
    }

    // A row that became TooBig or NotAccepted (Type) while the run was going does not take part any more.
    private static bool IsBlocked(BackupItemInfo item) =>
        item.State == BackupItemState.TooBig
        || (item.State == BackupItemState.NotAccepted && item.NotAcceptedReason == NotAcceptedReason.Type);

    // ---------------------------------------------------------------- the phone stops giving files

    /// <summary>
    /// The phone would not give a file. One such file is only a problem of that file (it gets a try, or in the fingerprint step
    /// a note). But when several DIFFERENT files in a row cannot be read, it is not about the files: most likely the photo
    /// permission was taken away while the run was going. Then the run ends as "media not allowed", and the tries it gave to the
    /// files of this streak are put back to "ready" (no tries, not "not accepted"), because it was not the files' fault.
    /// </summary>
    private async Task NoteUnreadableAsync(RunState run, string itemId, CancellationToken ct)
    {
        run.UnreadableStreak.Add(itemId);
        if (run.UnreadableStreak.Count < _options.MaxUnreadableFilesInARow)
        {
            return;
        }

        foreach (var id in run.UnreadableTriedItems)
        {
            await _store.MarkHashedAsync(id, CancellationToken.None);
        }

        run.UnreadableTriedItems.Clear();
        throw new RunEndedException(new BackupRunResult(
            BackupRunKind.MediaNotAllowed,
            "The phone stopped giving the photos and videos (the photo permission may have been removed), so the backup stopped. Nothing was lost. Allow the photo access and back up again."));
    }

    /// <summary>A file was read fine (or bytes went out): the streak of unreadable files is over.</summary>
    private static void NoteReadable(RunState run)
    {
        run.UnreadableStreak.Clear();
        run.UnreadableTriedItems.Clear();
    }
}
