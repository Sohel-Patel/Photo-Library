using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;

namespace PhotoLibrary.Backup.Storage;

/// <summary>Since when photos wait, and which runs there were (task 5.3b).</summary>
public sealed partial class BackupStore
{
    // An item the next backup would send.
    private const string IsWaiting = InTheBackup + " AND State IN ('New', 'Hashed', 'Uploading')";

    // Inside a scan or a change of the server: every waiting item has a time, and no other item has one.
    private async Task NoteWaitingAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText =
            $@"UPDATE Items SET WaitingSinceUtc = CASE WHEN {IsWaiting} THEN $now ELSE NULL END
               WHERE ({IsWaiting}) <> (WaitingSinceUtc IS NOT NULL)";
        command.Parameters.AddWithValue("$now", Utc(now));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Since when the photo that has waited longest waits, or null when none does.</summary>
    public Task<DateTimeOffset?> OldestWaitingAsync(CancellationToken cancellationToken) =>
        ReadDateAsync($"SELECT MIN(WaitingSinceUtc) FROM Items WHERE {IsWaiting}", null, cancellationToken);

    /// <summary>When a run to this server and account last ended as "complete", or null.</summary>
    public Task<DateTimeOffset?> LastFullBackupAsync(BackupTarget target, CancellationToken cancellationToken) =>
        ReadDateAsync(
            $"SELECT MAX(EndedUtc) FROM Runs WHERE Result = '{nameof(BackupRunKind.Complete)}' AND ServerId = $server AND UserName = $user COLLATE NOCASE",
            target, cancellationToken);

    /// <summary>
    /// The same for the server and account the list belongs to now, without the runs up to <paramref name="afterRunId"/> (they were about another
    /// backup choice). For the Backup tab (task 5.3e).
    /// </summary>
    public Task<DateTimeOffset?> LastFullBackupOfTheListAsync(long afterRunId, CancellationToken cancellationToken) =>
        InGateAsync(async () =>
        {
            await using var command = _connection.CreateCommand();
            command.CommandText =
                $"SELECT MAX(EndedUtc) FROM Runs WHERE Result = '{nameof(BackupRunKind.Complete)}' AND RunId > $after AND {OfTheList}";
            command.Parameters.AddWithValue("$after", afterRunId);
            return await command.ExecuteScalarAsync(cancellationToken) is string text ? ParseDate(text) : (DateTimeOffset?)null;
        }, cancellationToken);

    /// <summary>True when "Backup now" was tapped for the server and account the list belongs to now.</summary>
    public async Task<bool> HasRunByHandOfTheListAsync(CancellationToken cancellationToken) =>
        await ReadDateAsync(
            $"SELECT MIN(StartedUtc) FROM Runs WHERE StartedBy = '{nameof(RunStarter.ByHand)}' AND {OfTheList}",
            null, cancellationToken) is not null;

    private const string OfTheList =
        $"ServerId = (SELECT Value FROM Meta WHERE Key = '{ServerIdKey}') AND UserName = (SELECT Value FROM Meta WHERE Key = '{UserNameKey}') COLLATE NOCASE";

    /// <summary>True when "Backup now" was tapped at least once for this server and account.</summary>
    public async Task<bool> HasRunByHandAsync(BackupTarget target, CancellationToken cancellationToken) =>
        await ReadDateAsync(
            $"SELECT MIN(StartedUtc) FROM Runs WHERE StartedBy = '{nameof(RunStarter.ByHand)}' AND ServerId = $server AND UserName = $user COLLATE NOCASE",
            target, cancellationToken) is not null;

    private Task<DateTimeOffset?> ReadDateAsync(string sql, BackupTarget? target, CancellationToken cancellationToken) =>
        InGateAsync(async () =>
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = sql;
            if (target is not null)
            {
                command.Parameters.AddWithValue("$server", target.ServerId);
                command.Parameters.AddWithValue("$user", target.UserName);
            }

            return await command.ExecuteScalarAsync(cancellationToken) is string text ? ParseDate(text) : (DateTimeOffset?)null;
        }, cancellationToken);
}
