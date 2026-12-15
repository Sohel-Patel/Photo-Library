using PhotoLibrary.Backup.Remote;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.Engine;

/// <summary>The server said no to something the person asked for ("Back up again"). The sentence is ready for the screen.</summary>
public sealed class BackupServerException(string message, ServerResult result) : Exception(message)
{
    public ServerResult Result { get; } = result;
}

// What the Backup screen (task 3.8) asks for: the numbers, the lists, and the two buttons "Back up again" and "Try again".
public sealed partial class BackupEngine
{
    /// <summary>The numbers for the screen, from the phone's own list (no request to the server).</summary>
    public async Task<BackupSummary> GetSummaryAsync(CancellationToken cancellationToken)
    {
        var counts = await _store.CountByStateAsync(cancellationToken);
        var notAccepted = await _store.ListAsync(BackupItemState.NotAccepted, includeGone: false, cancellationToken);
        var runs = await _store.ListRunsAsync(1, cancellationToken);
        var lastRun = runs.Count > 0 ? runs[0] : null;

        // Never ended and not running now = the app was killed during it (or it was closed as "Interrupted" by a later start).
        var interrupted = lastRun is not null && !IsRunning
            && (lastRun.EndedUtc is null || lastRun.Result == BackupSummary.InterruptedResult);

        return new BackupSummary(
            BackedUp: (int)await _store.CountBackedUpPhotosAsync(cancellationToken), // once per fingerprint, not per phone file (T20)
            Waiting: counts[BackupItemState.New] + counts[BackupItemState.Hashed] + counts[BackupItemState.Uploading],
            NotAcceptedType: notAccepted.Count(i => i.NotAcceptedReason == NotAcceptedReason.Type),
            NotAcceptedRefused: notAccepted.Count(i => i.NotAcceptedReason == NotAcceptedReason.Refused),
            TooBig: counts[BackupItemState.TooBig],
            DeletedOnServer: counts[BackupItemState.DeletedOnServer],
            SkippedStillWriting: await _store.GetPendingSkippedAsync(cancellationToken),
            LastRun: lastRun,
            WaitingBytes: await _store.SumWaitingBytesAsync(cancellationToken),
            LastRunInterrupted: interrupted);
    }

    /// <summary>
    /// <see cref="GetSummaryAsync"/> plus the photos the phone has taken since the last scan: they count as "Waiting" now, not only after the next
    /// "Backup now". The phone's list is only READ here; the backup list is not changed (a scan can end uploads, so only a run does it).
    /// While a run goes on, or when the phone does not give the photos yet, it is the same as <see cref="GetSummaryAsync"/>.
    /// </summary>
    public async Task<BackupSummary> GetSummaryWithPhoneAsync(CancellationToken cancellationToken)
    {
        var summary = await GetSummaryAsync(cancellationToken);
        if (IsRunning || !_media.ReadsOriginals)
        {
            return summary;
        }

        var known = (await _store.ListAsync(null, includeGone: true, cancellationToken)).Select(i => i.ItemId).ToHashSet(StringComparer.Ordinal);
        int newItems = 0;
        long newBytes = 0;
        await foreach (var item in _media.ListAsync(cancellationToken).WithCancellation(cancellationToken))
        {
            if (!item.IsPending && !known.Contains(item.Id))
            {
                newItems++;
                newBytes += item.SizeBytes;
            }
        }

        return summary with { Waiting = summary.Waiting + newItems, WaitingBytes = summary.WaitingBytes + newBytes };
    }

    /// <summary>The items of one state, newest first (items gone from the phone are not listed).</summary>
    public Task<IReadOnlyList<BackupItemInfo>> ListAsync(BackupItemState state, CancellationToken cancellationToken) =>
        _store.ListAsync(state, includeGone: false, cancellationToken);

    /// <summary>
    /// "Back up again" for photos the person deleted forever on the server: the server forgets that it deleted these fingerprints, and
    /// the matching items on the phone go back to waiting, so the next run sends them. Returns how many phone items were put back.
    /// Throws <see cref="BackupServerException"/> when the server cannot be asked.
    /// </summary>
    public async Task<int> BackUpAgainAsync(IReadOnlyList<string> sha256s, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sha256s);
        if (sha256s.Count == 0)
        {
            return 0;
        }

        var status = await _server.GetStatusAsync(cancellationToken);
        if (!status.Ok)
        {
            throw new BackupServerException(Sentence("The server could not be asked", status), status);
        }

        var forget = await _server.ForgetAsync(sha256s, Math.Max(1, status.Value!.MaxHashesPerCheck), cancellationToken);
        if (!forget.Ok)
        {
            throw new BackupServerException(Sentence("The server could not forget these photos", forget), forget);
        }

        var wanted = new HashSet<string>(sha256s, StringComparer.OrdinalIgnoreCase);
        var reset = 0;
        foreach (var item in await _store.ListAsync(BackupItemState.DeletedOnServer, includeGone: false, cancellationToken))
        {
            if (item.Sha256 is not null && wanted.Contains(item.Sha256))
            {
                await _store.MarkHashedAsync(item.ItemId, cancellationToken);
                reset++;
            }
        }

        return reset;
    }

    /// <summary>
    /// "Try again" for items the server refused three times: back to waiting with no tries used, so the next run sends them now and
    /// not after the 24 hours. <paramref name="itemIds"/> null means all of them. Returns how many items were put back.
    /// </summary>
    public async Task<int> TryNotAcceptedAgainAsync(IReadOnlyList<string>? itemIds, CancellationToken cancellationToken)
    {
        var wanted = itemIds is null ? null : new HashSet<string>(itemIds, StringComparer.Ordinal);
        var reset = 0;
        foreach (var item in await _store.ListAsync(BackupItemState.NotAccepted, includeGone: false, cancellationToken))
        {
            if (item.NotAcceptedReason == NotAcceptedReason.Refused && (wanted is null || wanted.Contains(item.ItemId)))
            {
                await _store.MarkHashedAsync(item.ItemId, cancellationToken);
                reset++;
            }
        }

        return reset;
    }

    private static string Sentence(string what, ServerResult result) =>
        string.IsNullOrWhiteSpace(result.Message) ? $"{what}." : $"{what}: {result.Message}";
}
