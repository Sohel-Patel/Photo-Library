using System.Globalization;

using Microsoft.Data.Sqlite;

namespace PhotoLibrary.Backup.Storage;

/// <summary>The steps of one item that the engine (task 3.7c) needs on top of those of the scan and the fingerprints.</summary>
public sealed partial class BackupStore
{
    /// <summary>
    /// The item has nothing to do with the server any more: it is Hashed again (the fingerprint is still valid) or New (it is not).
    /// The upload address, the tries, the confirmation and the "not accepted" mark are all dropped. Used when the server lost a
    /// confirmed photo, when a type or size is accepted again, when "Back up again" or "Try again" is pressed.
    /// </summary>
    public Task MarkHashedAsync(string itemId, CancellationToken cancellationToken)
    {
        return UpdateOneAsync(
            $@"UPDATE Items SET State = CASE WHEN {FingerprintIsValid} THEN 'Hashed' ELSE 'New' END,
                   ConfirmedUtc = NULL, SentByThisPhone = 0, {ClearUploadAndTries}
               WHERE ItemId = $id",
            itemId, cancellationToken, null);
    }

    /// <summary>
    /// Drops a half upload the server no longer has (or that was abandoned) but keeps the tries: an Uploading item is Hashed again
    /// and its address and offset are forgotten.
    /// </summary>
    public Task DropUploadAsync(string itemId, CancellationToken cancellationToken) =>
        UpdateOneAsync($"UPDATE Items SET {ForgetUpload} WHERE ItemId = $id", itemId, cancellationToken, null);

    // A half upload is forgotten: an Uploading item goes back to Hashed (or New), every other state stays.
    private const string ForgetUpload =
        $@"State = CASE WHEN State = 'Uploading' THEN (CASE WHEN {FingerprintIsValid} THEN 'Hashed' ELSE 'New' END) ELSE State END,
           UploadPath = NULL, UploadStartedUtc = NULL, LastOffset = 0";

    /// <summary>One more try went wrong. Writes the sentence for the person and returns how many tries the item has now.</summary>
    public async Task<int> AddTryAsync(string itemId, string problem, CancellationToken cancellationToken)
    {
        return await InGateAsync(async () =>
        {
            await using var update = _connection.CreateCommand();
            update.CommandText = "UPDATE Items SET Tries = Tries + 1, LastProblem = $problem WHERE ItemId = $id RETURNING Tries";
            update.Parameters.AddWithValue("$problem", problem);
            update.Parameters.AddWithValue("$id", itemId);
            return Convert.ToInt32(await update.ExecuteScalarAsync(cancellationToken) ?? 0, CultureInfo.InvariantCulture);
        }, cancellationToken);
    }


    // ---------------------------------------------------------------- the record of the runs

    /// <summary>
    /// Writes down that a run starts. A run that never ended (the app was killed) is closed as "Interrupted" first, so the record
    /// has no open rows except the one that is running now. Returns the run's number. An automatic run that never ended is no problem for the
    /// person (Android ends such jobs when it likes), so it is closed as "goes on later".
    /// </summary>
    public async Task<long> BeginRunAsync(BackupTarget target, CancellationToken cancellationToken, Engine.RunStarter startedBy = Engine.RunStarter.ByHand)
    {
        return await InGateAsync(async () =>
        {
            var now = Utc(_time.GetUtcNow());
            await using var transaction = (SqliteTransaction)await _connection.BeginTransactionAsync(cancellationToken);

            await using (var close = _connection.CreateCommand())
            {
                close.CommandText =
                    $@"UPDATE Runs SET EndedUtc = StartedUtc,
                         Result = CASE StartedBy WHEN $automatic THEN '{nameof(Engine.BackupRunKind.TimeIsUp)}' ELSE '{Engine.BackupSummary.InterruptedResult}' END,
                         Message = CASE StartedBy WHEN $automatic THEN $later ELSE 'The app was closed during this backup.' END
                       WHERE EndedUtc IS NULL";
                close.Parameters.AddWithValue("$automatic", nameof(Engine.RunStarter.Automatic));
                close.Parameters.AddWithValue("$later", App.BackupTexts.GoesOnLater);
                await close.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var insert = _connection.CreateCommand();
            insert.CommandText =
                "INSERT INTO Runs (ServerId, UserName, StartedUtc, StartedBy) VALUES ($server, $user, $now, $by); SELECT last_insert_rowid()";
            insert.Parameters.AddWithValue("$by", startedBy.ToString());
            insert.Parameters.AddWithValue("$server", target.ServerId);
            insert.Parameters.AddWithValue("$user", target.UserName);
            insert.Parameters.AddWithValue("$now", now);
            var runId = Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);

            await transaction.CommitAsync(cancellationToken);
            return runId;
        }, cancellationToken);
    }

    /// <summary>Writes down how a run ended: the result name, the sentence for the screen and the counts.</summary>
    public async Task EndRunAsync(
        long runId, string result, string message, int itemsConfirmed, int itemsUploaded, long bytesSent, CancellationToken cancellationToken)
    {
        await InGateAsync(async () =>
        {
            await using var command = _connection.CreateCommand();
            command.CommandText =
                @"UPDATE Runs SET EndedUtc = $now, Result = $result, Message = $message,
                      ItemsConfirmed = $confirmed, ItemsUploaded = $uploaded, BytesSent = $bytes
                  WHERE RunId = $id";
            command.Parameters.AddWithValue("$now", Utc(_time.GetUtcNow()));
            command.Parameters.AddWithValue("$result", result);
            command.Parameters.AddWithValue("$message", message);
            command.Parameters.AddWithValue("$confirmed", itemsConfirmed);
            command.Parameters.AddWithValue("$uploaded", itemsUploaded);
            command.Parameters.AddWithValue("$bytes", bytesSent);
            command.Parameters.AddWithValue("$id", runId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return 0;
        }, cancellationToken);
    }

    /// <summary>The runs, newest first (at most <paramref name="max"/>).</summary>
    public async Task<IReadOnlyList<BackupRunInfo>> ListRunsAsync(int max, CancellationToken cancellationToken)
    {
        return await InGateAsync(async () =>
        {
            await using var command = _connection.CreateCommand();
            command.CommandText =
                @"SELECT RunId, ServerId, UserName, StartedUtc, EndedUtc, Result, Message, ItemsConfirmed, ItemsUploaded, BytesSent, StartedBy
                  FROM Runs ORDER BY RunId DESC LIMIT $max";
            command.Parameters.AddWithValue("$max", max);

            var runs = new List<BackupRunInfo>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                runs.Add(new BackupRunInfo(
                    RunId: reader.GetInt64(0),
                    ServerId: reader.GetString(1),
                    UserName: reader.GetString(2),
                    StartedUtc: ParseDate(reader.GetString(3)),
                    EndedUtc: NullableDate(reader, 4),
                    Result: NullableString(reader, 5),
                    Message: NullableString(reader, 6),
                    ItemsConfirmed: reader.GetInt32(7),
                    ItemsUploaded: reader.GetInt32(8),
                    BytesSent: reader.GetInt64(9),
                    StartedBy: Enum.Parse<Engine.RunStarter>(reader.GetString(10))));
            }

            return runs;
        }, cancellationToken);
    }

    // ---------------------------------------------------------------- small facts of the last scan

    private const string PendingSkippedKey = "PendingSkipped";

    /// <summary>How many items the last scan skipped because the phone was still writing them (shown in the summary).</summary>
    public Task SetPendingSkippedAsync(int count, CancellationToken cancellationToken)
    {
        return InGateAsync(async () =>
        {
            await WriteMetaAsync(PendingSkippedKey, count.ToString(CultureInfo.InvariantCulture), cancellationToken);
            return 0;
        }, cancellationToken);
    }

    public async Task<int> GetPendingSkippedAsync(CancellationToken cancellationToken)
    {
        var text = await InGateAsync(() => ReadMetaAsync(PendingSkippedKey, cancellationToken), cancellationToken);
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0;
    }
}
