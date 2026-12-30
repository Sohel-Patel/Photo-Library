using System.Globalization;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Backup.Scanning;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.Backup.Engine;

// Talking to the server from inside a run: the pause gate, waiting for a server that is off, the "different server" check, the room.
public sealed partial class BackupEngine
{
    /// <summary>
    /// Sends one call. While the backup is paused nothing is sent (it waits first). When the server is off (no answer, or 5xx) it waits
    /// for the server (30 minutes at most) and sends the same call again; a login that ended ends the run.
    /// </summary>
    private async Task<T> CallAsync<T>(RunState run, Func<Task<T>> send, CancellationToken ct)
        where T : ServerResult
    {
        while (true)
        {
            await GateAsync(run, ct);
            var result = await send();

            if (result.ServerIsOff)
            {
                run.ServerFailuresInARow++;
                if (run.ServerFailuresInARow > _options.MaxServerFailuresInARow)
                {
                    throw new RunEndedException(new BackupRunResult(
                        BackupRunKind.ServerOff, "The server keeps failing, so the backup stopped. Try again later."));
                }

                await WaitForServerAsync(run, ct);
                continue;
            }

            run.ServerFailuresInARow = 0;
            if (result.Problem == ServerProblem.LoginEnded)
            {
                throw new RunEndedException(new BackupRunResult(
                    BackupRunKind.LoginEnded, "You are logged out. Log in again to go on with the backup."));
            }

            return result;
        }
    }

    /// <summary>Waits while the backup is paused. Stop wins over Pause (the token throws). A pause that lasts longer than the limit ends the run cleanly.</summary>
    private async Task GateAsync(RunState run, CancellationToken ct)
    {
        while (_pause.IsPaused)
        {
            var reason = _pause.Reason ?? "paused";
            run.Progress.Update(p => p with { Stage = BackupStage.Paused, Reason = reason });

            if (run.Limits.PauseWait <= TimeSpan.Zero || !await _pause.WaitForResumeAsync(run.Limits.PauseWait, _time, ct))
            {
                throw new RunEndedException(new BackupRunResult(
                    BackupRunKind.Paused, $"The backup is paused: {reason}. It goes on from here next time.", Reason: reason));
            }
        }
    }

    /// <summary>
    /// The server did not answer. Asks <c>server/info</c> now and then every 30 seconds until it answers. When it does, the server must
    /// be the same one (<c>ServerId</c>). After 30 minutes without an answer the run ends as "server off". No try is counted.
    /// </summary>
    private async Task WaitForServerAsync(RunState run, CancellationToken ct)
    {
        var before = run.Progress.Current.Stage;
        var started = _time.GetUtcNow();
        run.Progress.Update(p => p with { Stage = BackupStage.WaitingForServer, Reason = null });

        while (true)
        {
            await GateAsync(run, ct);
            var info = await _server.GetInfoAsync(ct);
            if (info.Ok)
            {
                EnsureSameServer(run, info.Value!.ServerId);
                run.Progress.Update(p => p with { Stage = before, Reason = null });
                return;
            }

            var remaining = run.Limits.ServerWait - (_time.GetUtcNow() - started);
            if (remaining <= TimeSpan.Zero)
            {
                if (run.Limits.StartedBy == RunStarter.Automatic)
                {
                    throw new RunEndedException(new BackupRunResult(BackupRunKind.ServerOff, BackupTexts.ServerOffGoesOnLater));
                }

                var minutes = Math.Max(1, (int)run.Limits.ServerWait.TotalMinutes);
                throw new RunEndedException(new BackupRunResult(
                    BackupRunKind.ServerOff,
                    string.Create(CultureInfo.InvariantCulture, $"The server did not answer for {minutes} minutes. The backup goes on when you start it again.")));
            }

            await Task.Delay(remaining < _options.ServerPollInterval ? remaining : _options.ServerPollInterval, _time, ct);
        }
    }

    // The address answers, but is it the server these photos are backed up to? (The app's chain throws for a stranger, which
    // reads as "cannot reach"; the check here is for the case where the chain let a different server's answer through.)
    private static void EnsureSameServer(RunState run, Guid? serverId)
    {
        var same = serverId is { } id
            && (Guid.TryParse(run.Target.ServerId, out var expected)
                ? id == expected
                : string.Equals(id.ToString(), run.Target.ServerId, StringComparison.OrdinalIgnoreCase));

        if (!same)
        {
            throw new RunEndedException(new BackupRunResult(
                BackupRunKind.DifferentServer,
                "This address is not the server your photos are backed up to. Nothing was changed or sent."));
        }
    }

    private static RunEndedException EndedBecause(RunState run, ServerResult result, string what)
    {
        _ = run;
        return new RunEndedException(new BackupRunResult(
            BackupRunKind.Failed,
            string.IsNullOrWhiteSpace(result.Message) ? $"{what}." : $"{what}: {result.Message}"));
    }

    // ---------------------------------------------------------------- the server's status: room, limits, types

    private async Task ReadStatusAsync(RunState run, CancellationToken ct)
    {
        var status = await CallAsync(run, () => _server.GetStatusAsync(ct), ct);
        if (!status.Ok)
        {
            throw EndedBecause(run, status, "The server did not say how much room it has");
        }

        ApplyStatus(run, status.Value!);
    }

    private static void ApplyStatus(RunState run, ServerStatusResponse status)
    {
        run.Status = status;
        run.AcceptedTypes = new HashSet<string>(status.AcceptedMimeTypes, StringComparer.OrdinalIgnoreCase);
        Interlocked.Exchange(ref run.RoomLeft, status.RoomBytes);
        run.FilesSinceStatus = 0;
        Interlocked.Exchange(ref run.BytesSinceStatus, 0);
        run.UploadsClosedReason = status.UploadsAccepted
            ? null
            : status.Reason ?? "The server does not take uploads right now.";
    }

    /// <summary>The status is read again every <see cref="BackupEngineOptions.StatusReadEveryFiles"/> files or <see cref="BackupEngineOptions.StatusReadEveryBytes"/> bytes.</summary>
    private async Task RefreshStatusIfDueAsync(RunState run, CancellationToken ct)
    {
        if (run.FilesSinceStatus >= _options.StatusReadEveryFiles
            || Interlocked.Read(ref run.BytesSinceStatus) >= _options.StatusReadEveryBytes)
        {
            await ReadStatusAsync(run, ct);
        }
    }

    /// <summary>
    /// The server answered 507 (no room) for an upload start. Reads the status again: when uploads are not taken any more, the run stops
    /// sending (it still fingerprints and checks); otherwise only THIS file waits for the next run and smaller files go on.
    /// </summary>
    private async Task NoteNoRoomAsync(RunState run, BackupItemInfo item, string? serverWords, CancellationToken ct)
    {
        await ReadStatusAsync(run, ct);
        run.RoomSkipped = true;
        run.RoomReason ??= string.IsNullOrWhiteSpace(serverWords) ? RoomSentence(run, item) : serverWords;
    }

    private static string RoomSentence(RunState run, BackupItemInfo item) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"The server has room for {ByteText.Format(Math.Max(0, Interlocked.Read(ref run.RoomLeft)))} more, and \"{item.FileName}\" ({ByteText.Format(item.SizeBytes)}) does not fit.");

    // ---------------------------------------------------------------- half uploads the server should drop

    private async Task DropAbandonedUploadsAsync(RunState run, IReadOnlyList<AbandonedUpload> abandoned, CancellationToken ct)
    {
        foreach (var upload in abandoned)
        {
            await TryDeleteUploadAsync(run, upload.UploadPath, ct);
        }
    }

    /// <summary>Asks the server to drop a half upload and free its space. Best effort: any answer, or none, is fine.</summary>
    private async Task TryDeleteUploadAsync(RunState run, string? uploadPath, CancellationToken ct)
    {
        if (uploadPath is null)
        {
            return;
        }

        await GateAsync(run, ct);
        _ = await _tus.DeleteAsync(uploadPath, ct);
    }
}
