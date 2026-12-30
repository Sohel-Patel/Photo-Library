using System.Globalization;

using Microsoft.Data.Sqlite;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Scanning;

namespace PhotoLibrary.Backup.Storage;

/// <summary>What <see cref="BackupStore.BindTargetAsync"/> did.</summary>
/// <param name="WasReset">True when the list belonged to another server or account and its states were forgotten.</param>
/// <param name="ItemsReset">How many items had a state, an upload or tries that were dropped.</param>
public sealed record TargetBinding(bool WasReset, int ItemsReset);

/// <summary>
/// The phone's own backup list: one SQLite file in the app's private folder. One row per phone item (<see cref="BackupItemInfo"/>),
/// a record of the runs, and the server and account the states belong to.
/// <para>
/// Every change is one short transaction, so a cut at any moment (the app is killed, the battery dies) leaves a correct list.
/// No token or password is ever stored here.
/// </para>
/// </summary>
public sealed partial class BackupStore : IAsyncDisposable
{
    /// <summary>The newest layout of the file this code can read and write.</summary>
    public const int SchemaVersion = 4;

    private const string ServerIdKey = "ServerId";
    private const string UserNameKey = "UserName";
    private const string SchemaVersionKey = "SchemaVersion";

    // One list of columns, in this order, for every SELECT: ReadItem reads by position.
    private const string Columns =
        "ItemId, FileName, MimeType, SizeBytes, ModifiedMs, Generation, " +
        "Sha256, HashedSizeBytes, HashedModifiedMs, HashedGeneration, " +
        "State, NotAcceptedReason, NotAcceptedAtUtc, " +
        "UploadPath, UploadStartedUtc, LastOffset, Tries, LastProblem, " +
        "FirstSeenUtc, ConfirmedUtc, SentByThisPhone, GoneFromPhoneUtc, TakenMs, Folder, OutsideChoiceUtc";

    // The items the backup works on: still on the phone, and taken by the person's choice (task 5.2).
    private const string InTheBackup = "GoneFromPhoneUtc IS NULL AND OutsideChoiceUtc IS NULL";

    // The fingerprint belongs to the file as it is now. "IS" compares NULL with NULL as equal (Android 10 has no generation).
    private const string FingerprintIsValid =
        "Sha256 IS NOT NULL AND HashedSizeBytes = SizeBytes AND HashedModifiedMs = ModifiedMs AND HashedGeneration IS Generation";

    private readonly SqliteConnection _connection;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private BackupStore(SqliteConnection connection, TimeProvider time)
    {
        _connection = connection;
        _time = time;
    }

    /// <summary>Opens (and, the first time, creates) the list at <paramref name="databasePath"/>.</summary>
    public static Task<BackupStore> OpenAsync(string databasePath, TimeProvider? timeProvider, CancellationToken cancellationToken) =>
        OpenAsync(databasePath, timeProvider, afterUpgradeStep: null, cancellationToken);

    /// <param name="afterUpgradeStep">Only for tests: called after every step of the upgrade of an old list, before anything is final.</param>
    internal static async Task<BackupStore> OpenAsync(string databasePath, TimeProvider? timeProvider, Action? afterUpgradeStep, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false, // closing the store really closes the file
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            // WAL: a cut in the middle of a write cannot damage the file. NORMAL is safe with WAL (a power cut may lose the
            // last step, never corrupt the list; a lost step is found again by the next run).
            await ExecuteAsync(connection, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;", cancellationToken);
            await CreateOrCheckSchemaAsync(connection, (timeProvider ?? TimeProvider.System).GetUtcNow(), afterUpgradeStep, cancellationToken);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        return new BackupStore(connection, timeProvider ?? TimeProvider.System);
    }

    // ---------------------------------------------------------------- target (server + account)

    /// <summary>
    /// Says which server and account this run is for. The first time it only remembers them. When they differ from the
    /// saved ones, every state goes back to Hashed (the fingerprint is still valid) or New, and upload addresses, tries,
    /// confirmations and "not accepted" marks are dropped. <b>The fingerprints are kept</b>: they do not depend on the server,
    /// so nothing is read again. Rows of items gone from the phone are kept as history, and so are the marks of the backup choice
    /// (it is a setting of the phone, not of the server).
    /// </summary>
    public async Task<TargetBinding> BindTargetAsync(BackupTarget target, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target.ServerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.UserName);

        return await InGateAsync(async () =>
        {
            await using var transaction = (SqliteTransaction)await _connection.BeginTransactionAsync(cancellationToken);

            var savedServer = await ReadMetaAsync(ServerIdKey, cancellationToken);
            var savedUser = await ReadMetaAsync(UserNameKey, cancellationToken);
            var sameTarget = string.Equals(savedServer, target.ServerId, StringComparison.Ordinal)
                && string.Equals(savedUser, target.UserName, StringComparison.OrdinalIgnoreCase);

            var binding = new TargetBinding(false, 0);
            if (!sameTarget)
            {
                var hasRows = await ScalarLongAsync("SELECT COUNT(*) FROM Items", cancellationToken) > 0;
                if (savedServer is not null || hasRows)
                {
                    var touched = await ScalarLongAsync(
                        "SELECT COUNT(*) FROM Items WHERE State NOT IN ('New', 'Hashed') OR UploadPath IS NOT NULL OR Tries > 0 OR ConfirmedUtc IS NOT NULL",
                        cancellationToken);

                    await ExecuteAsync(_connection,
                        $@"UPDATE Items SET
                             State = CASE WHEN {FingerprintIsValid} THEN 'Hashed' ELSE 'New' END,
                             NotAcceptedReason = NULL, NotAcceptedAtUtc = NULL,
                             UploadPath = NULL, UploadStartedUtc = NULL, LastOffset = 0,
                             Tries = 0, LastProblem = NULL,
                             ConfirmedUtc = NULL, SentByThisPhone = 0, WaitingSinceUtc = NULL",
                        cancellationToken);
                    await NoteWaitingAsync(_time.GetUtcNow(), cancellationToken); // for this server they all wait from now on

                    binding = new TargetBinding(true, (int)touched);
                }

                await WriteMetaAsync(ServerIdKey, target.ServerId, cancellationToken);
                await WriteMetaAsync(UserNameKey, target.UserName, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return binding;
        }, cancellationToken);
    }

    /// <summary>The server and account the states belong to, or null before the first run.</summary>
    public async Task<BackupTarget?> GetTargetAsync(CancellationToken cancellationToken)
    {
        return await InGateAsync(async () =>
        {
            var server = await ReadMetaAsync(ServerIdKey, cancellationToken);
            var user = await ReadMetaAsync(UserNameKey, cancellationToken);
            return server is null || user is null ? null : new BackupTarget(server, user);
        }, cancellationToken);
    }

    // ---------------------------------------------------------------- scan

    /// <summary>
    /// Puts the phone's list into the backup list, in ONE transaction (all or nothing).
    /// <list type="bullet">
    /// <item>New items get a row in state New.</item>
    /// <item>A changed size, modified date or generation: the fingerprint is out of date, the row goes back to New, a half upload is abandoned.</item>
    /// <item>Items no longer listed get <c>GoneFromPhoneUtc</c> (the row stays as history). Call this ONLY with a complete list: a list that
    /// stopped half way would make everything after it look gone.</item>
    /// <item>Pending items are skipped: no row is made, an existing row is left as it is (not changed, not gone).</item>
    /// <item>Every row gets its folder and the mark "outside the choice" (or loses it) for <paramref name="choice"/>. An item that is now
    /// outside keeps its state and fingerprint; only a half upload is abandoned.</item>
    /// </list>
    /// </summary>
    public async Task<ScanResult> ApplyScanAsync(IEnumerable<PhoneItem> listed, BackupChoice choice, CancellationToken cancellationToken)
    {
        // The last entry wins when the phone lists one id twice.
        var byId = new Dictionary<string, PhoneItem>(StringComparer.Ordinal);
        foreach (var item in listed)
        {
            byId[item.Id] = item;
        }

        return await InGateAsync(async () =>
        {
            var now = _time.GetUtcNow();
            var existing = (await ReadItemsAsync(null, includeGone: true, cancellationToken))
                .ToDictionary(i => i.ItemId, StringComparer.Ordinal);

            int added = 0, changed = 0, renamed = 0, unchanged = 0, gone = 0, returned = 0, inside = 0, outside = 0;
            var pending = new HashSet<string>(StringComparer.Ordinal);
            var abandoned = new List<AbandonedUpload>();

            await using var transaction = (SqliteTransaction)await _connection.BeginTransactionAsync(cancellationToken);

            foreach (var item in byId.Values)
            {
                existing.TryGetValue(item.Id, out var row);

                var inChoice = CameraFolderRules.IsInChoice(choice, item);
                if (inChoice)
                {
                    inside++;
                }
                else
                {
                    outside++;
                }

                if (item.IsPending)
                {
                    if (inChoice)
                    {
                        pending.Add(item.Id);
                    }

                    if (row is not null)
                    {
                        if (!inChoice && row.UploadPath is not null)
                        {
                            abandoned.Add(new AbandonedUpload(row.ItemId, row.UploadPath));
                        }

                        await UpdatePlaceAsync(row, item, inChoice, now, cancellationToken);
                    }

                    if (row?.IsGone == true)
                    {
                        await ClearGoneAsync(item.Id, cancellationToken);
                        returned++;
                    }

                    continue;
                }

                if (row?.IsGone == true)
                {
                    returned++;
                }

                var change = ScanRules.Compare(row, item, inChoice);
                switch (change)
                {
                    case ScanChange.New:
                        await InsertNewAsync(item, inChoice, now, cancellationToken);
                        added++;
                        break;

                    case ScanChange.Changed:
                        if (row!.UploadPath is not null)
                        {
                            abandoned.Add(new AbandonedUpload(row.ItemId, row.UploadPath));
                        }

                        await ResetChangedAsync(item, cancellationToken);
                        changed++;
                        break;

                    case ScanChange.Renamed:
                        await UpdateNamesAsync(item, row!.IsGone, cancellationToken);
                        renamed++;
                        break;

                    default:
                        if (row!.IsGone)
                        {
                            await ClearGoneAsync(item.Id, cancellationToken);
                        }

                        unchanged++;
                        break;
                }

                if (row is not null)
                {
                    if (!inChoice && row.UploadPath is not null && change != ScanChange.Changed) // a changed file's upload is in the list already
                    {
                        abandoned.Add(new AbandonedUpload(row.ItemId, row.UploadPath));
                    }

                    await UpdatePlaceAsync(row, item, inChoice, now, cancellationToken);
                }
            }

            foreach (var row in existing.Values)
            {
                if (byId.ContainsKey(row.ItemId) || row.IsGone)
                {
                    continue;
                }

                if (row.UploadPath is not null)
                {
                    abandoned.Add(new AbandonedUpload(row.ItemId, row.UploadPath));
                }

                await MarkGoneAsync(row, now, cancellationToken);
                gone++;
            }

            await RecordChoiceAsync(choice, cancellationToken);
            await NoteWaitingAsync(now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new ScanResult(added, changed, renamed, unchanged, gone, returned, pending, abandoned, inside, outside);
        }, cancellationToken);
    }

    // ---------------------------------------------------------------- the choice the list is sorted with

    private const string ChoiceKey = "Choice";
    private const string ChoiceRunKey = "ChoiceRunId";

    // Inside the scan's transaction. A list without the entry was sorted for "Everything": that is all there was before (task 5.2).
    private async Task RecordChoiceAsync(BackupChoice choice, CancellationToken cancellationToken)
    {
        if (await ReadChoiceAsync(cancellationToken) == choice)
        {
            return;
        }

        await WriteMetaAsync(ChoiceKey, choice.ToString(), cancellationToken);

        // The runs that had ENDED were about the other choice. (A run that does this scan itself is not ended yet.)
        var last = await ScalarLongAsync("SELECT COALESCE(MAX(RunId), 0) FROM Runs WHERE EndedUtc IS NOT NULL", cancellationToken);
        await WriteMetaAsync(ChoiceRunKey, last.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    private async Task<BackupChoice> ReadChoiceAsync(CancellationToken cancellationToken) =>
        Enum.TryParse<BackupChoice>(await ReadMetaAsync(ChoiceKey, cancellationToken), out var choice) ? choice : BackupChoice.Everything;

    /// <summary>True when the list has items that were sorted for another choice than this one.</summary>
    public Task<bool> NeedsScanForAsync(BackupChoice choice, CancellationToken cancellationToken) =>
        InGateAsync(async () =>
            await ReadChoiceAsync(cancellationToken) != choice
            && await ScalarLongAsync("SELECT EXISTS (SELECT 1 FROM Items)", cancellationToken) != 0, cancellationToken);

    /// <summary>The newest run that belongs to an earlier choice (0 = none): what it said is not about the choice of now.</summary>
    public async Task<long> LastRunOfAnotherChoiceAsync(CancellationToken cancellationToken)
    {
        var text = await InGateAsync(() => ReadMetaAsync(ChoiceRunKey, cancellationToken), cancellationToken);
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;
    }

    // ---------------------------------------------------------------- reading

    /// <summary>
    /// The items of one state (or all), newest first (modified date, then id). <paramref name="includeGone"/> false: only the items the backup
    /// works on, that is, still on the phone and inside the backup choice. True: every row of the list.
    /// </summary>
    public async Task<IReadOnlyList<BackupItemInfo>> ListAsync(BackupItemState? state, bool includeGone, CancellationToken cancellationToken)
    {
        return await InGateAsync(() => ReadItemsAsync(state, includeGone, cancellationToken), cancellationToken);
    }

    public async Task<BackupItemInfo?> GetAsync(string itemId, CancellationToken cancellationToken)
    {
        return await InGateAsync(async () =>
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = $"SELECT {Columns} FROM Items WHERE ItemId = $id";
            command.Parameters.AddWithValue("$id", itemId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await reader.ReadAsync(cancellationToken) ? ReadItem(reader) : null;
        }, cancellationToken);
    }

    /// <summary>How many items are in each state. Only items still on the phone and inside the backup choice count (history rows do not).</summary>
    public async Task<IReadOnlyDictionary<BackupItemState, int>> CountByStateAsync(CancellationToken cancellationToken)
    {
        return await InGateAsync(async () =>
        {
            var counts = Enum.GetValues<BackupItemState>().ToDictionary(s => s, _ => 0);
            await using var command = _connection.CreateCommand();
            command.CommandText = $"SELECT State, COUNT(*) FROM Items WHERE {InTheBackup} GROUP BY State";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                counts[Enum.Parse<BackupItemState>(reader.GetString(0))] = reader.GetInt32(1);
            }

            return counts;
        }, cancellationToken);
    }

    /// <summary>
    /// How many DIFFERENT photos and videos of the phone the server has (T20, finding 2): backed-up items still on the phone, counted once per
    /// fingerprint. Two copies of one photo (a download from the app, a copy in another folder, the same picture saved twice) are one photo,
    /// so they do not make "Backed up" go up. An item without a fingerprint (never expected for a confirmed item) counts on its own.
    /// Items outside the backup choice count too: the server has them, so they are safe (task 5.2).
    /// </summary>
    public Task<long> CountBackedUpPhotosAsync(CancellationToken cancellationToken) =>
        InGateAsync(() => ScalarLongAsync(
            @"SELECT (SELECT COUNT(DISTINCT Sha256) FROM Items WHERE GoneFromPhoneUtc IS NULL AND State = 'Confirmed' AND Sha256 IS NOT NULL)
                   + (SELECT COUNT(*) FROM Items WHERE GoneFromPhoneUtc IS NULL AND State = 'Confirmed' AND Sha256 IS NULL)",
            cancellationToken), cancellationToken);

    /// <summary>
    /// About how many bytes the waiting items still have to send (New, Hashed, Uploading; for a half-sent file only the part after its
    /// saved offset). Only items still on the phone and inside the choice count. For the Backup screen's "About 3.2 GB to send" (task 3.8).
    /// </summary>
    public Task<long> SumWaitingBytesAsync(CancellationToken cancellationToken) =>
        InGateAsync(() => ScalarLongAsync(
            $@"SELECT COALESCE(SUM(MAX(SizeBytes - LastOffset, 0)), 0) FROM Items
              WHERE {InTheBackup} AND State IN ('New', 'Hashed', 'Uploading')",
            cancellationToken), cancellationToken);

    /// <summary>
    /// The items on the phone inside and outside the backup choice, and the albums of those outside that the server does not have
    /// (album name and count, no file names; the biggest first). As the last scan marked them.
    /// </summary>
    public async Task<ChoiceCounts> CountChoiceAsync(CancellationToken cancellationToken)
    {
        return await InGateAsync(async () =>
        {
            int inside = 0, outside = 0;
            var albums = new List<string>(); // one entry per item: the folder's album
            await using var command = _connection.CreateCommand();
            command.CommandText =
                @"SELECT Folder, OutsideChoiceUtc IS NOT NULL, COUNT(*), SUM(State <> 'Confirmed') FROM Items
                  WHERE GoneFromPhoneUtc IS NULL GROUP BY 1, 2";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (reader.GetInt64(1) == 0)
                {
                    inside += reader.GetInt32(2);
                    continue;
                }

                outside += reader.GetInt32(2);
                albums.AddRange(Enumerable.Repeat(PhoneFolders.Album(NullableString(reader, 0)), reader.GetInt32(3)));
            }

            return new ChoiceCounts(inside, outside, AlbumCount.Of(albums));
        }, cancellationToken);
    }

    // ---------------------------------------------------------------- changes of one item

    /// <summary>
    /// Saves the fingerprint of an item, for the file as it was when <paramref name="item"/> was read from the list.
    /// Returns false (and saves nothing) when the row has changed since: the file was changed meanwhile, so this fingerprint is not valid.
    /// A New item becomes Hashed; any other state stays.
    /// </summary>
    public async Task<bool> SaveFingerprintAsync(BackupItemInfo item, string sha256, CancellationToken cancellationToken)
    {
        if (sha256.Length != 64 || !sha256.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            throw new ArgumentException("A fingerprint is 64 lower-case hex characters.", nameof(sha256));
        }

        return await InGateAsync(async () =>
        {
            await using var command = _connection.CreateCommand();
            command.CommandText =
                @"UPDATE Items SET Sha256 = $sha, HashedSizeBytes = $size, HashedModifiedMs = $mod, HashedGeneration = $gen,
                      State = CASE WHEN State = 'New' THEN 'Hashed' ELSE State END, LastProblem = NULL
                  WHERE ItemId = $id AND SizeBytes = $size AND ModifiedMs = $mod AND Generation IS $gen";
            command.Parameters.AddWithValue("$sha", sha256);
            command.Parameters.AddWithValue("$size", item.SizeBytes);
            command.Parameters.AddWithValue("$mod", item.ModifiedMs);
            command.Parameters.AddWithValue("$gen", (object?)item.Generation ?? DBNull.Value);
            command.Parameters.AddWithValue("$id", item.ItemId);
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }, cancellationToken);
    }

    /// <summary>Writes a short plain sentence about what went wrong with an item (shown to the person). Null clears it.</summary>
    public Task NoteProblemAsync(string itemId, string? problem, CancellationToken cancellationToken)
    {
        return UpdateOneAsync("UPDATE Items SET LastProblem = $p WHERE ItemId = $id", itemId, cancellationToken,
            c => c.Parameters.AddWithValue("$p", (object?)problem ?? DBNull.Value));
    }

    /// <summary>An upload was started (or is being continued): remembers its address (a path only) and how far it got.</summary>
    public Task MarkUploadingAsync(string itemId, string uploadPath, long offset, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        return UpdateOneAsync(
            "UPDATE Items SET State = 'Uploading', UploadPath = $path, UploadStartedUtc = COALESCE(UploadStartedUtc, $now), LastOffset = $offset WHERE ItemId = $id",
            itemId, cancellationToken,
            c =>
            {
                c.Parameters.AddWithValue("$path", uploadPath);
                c.Parameters.AddWithValue("$now", Utc(now));
                c.Parameters.AddWithValue("$offset", offset);
            });
    }

    /// <summary>The server has taken <paramref name="offset"/> bytes so far.</summary>
    public Task SaveOffsetAsync(string itemId, long offset, CancellationToken cancellationToken)
    {
        return UpdateOneAsync("UPDATE Items SET LastOffset = $offset WHERE ItemId = $id AND State = 'Uploading'", itemId, cancellationToken,
            c => c.Parameters.AddWithValue("$offset", offset));
    }

    /// <summary>assets/check said the server has the file. <paramref name="sentByThisPhone"/>: this phone sent the bytes (false: the server already had them).</summary>
    public Task MarkConfirmedAsync(string itemId, bool sentByThisPhone, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        return UpdateOneAsync(
            $@"UPDATE Items SET State = 'Confirmed', ConfirmedUtc = $now, SentByThisPhone = $sent, {ClearUploadAndTries}
               WHERE ItemId = $id",
            itemId, cancellationToken,
            c =>
            {
                c.Parameters.AddWithValue("$now", Utc(now));
                c.Parameters.AddWithValue("$sent", sentByThisPhone ? 1 : 0);
            });
    }

    /// <summary>The server has this fingerprint on its "deleted forever" list.</summary>
    public Task MarkDeletedOnServerAsync(string itemId, CancellationToken cancellationToken)
    {
        return UpdateOneAsync(
            $"UPDATE Items SET State = 'DeletedOnServer', ConfirmedUtc = NULL, SentByThisPhone = 0, {ClearUploadAndTries} WHERE ItemId = $id",
            itemId, cancellationToken, null);
    }

    /// <summary>The item is not uploaded: the server does not take its type, or refused it three times.</summary>
    public Task MarkNotAcceptedAsync(string itemId, NotAcceptedReason reason, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        return UpdateOneAsync(
            @"UPDATE Items SET State = 'NotAccepted', NotAcceptedReason = $reason, NotAcceptedAtUtc = $now, ConfirmedUtc = NULL, SentByThisPhone = 0,
                  UploadPath = NULL, UploadStartedUtc = NULL, LastOffset = 0, WaitingSinceUtc = NULL
              WHERE ItemId = $id",
            itemId, cancellationToken,
            c =>
            {
                c.Parameters.AddWithValue("$reason", reason.ToString());
                c.Parameters.AddWithValue("$now", Utc(now));
            });
    }

    /// <summary>The item is larger than the server's biggest file.</summary>
    public Task MarkTooBigAsync(string itemId, CancellationToken cancellationToken)
    {
        return UpdateOneAsync(
            $"UPDATE Items SET State = 'TooBig', ConfirmedUtc = NULL, SentByThisPhone = 0, {ClearUploadAndTries} WHERE ItemId = $id",
            itemId, cancellationToken, null);
    }

    // What an item forgets when it leaves "uploading" for good. (An item that waits again gets a new "waiting since" at the next scan.)
    private const string ClearUploadAndTries =
        "WaitingSinceUtc = NULL, UploadPath = NULL, UploadStartedUtc = NULL, LastOffset = 0, Tries = 0, LastProblem = NULL, NotAcceptedReason = NULL, NotAcceptedAtUtc = NULL";

    // ---------------------------------------------------------------- private: the scan's writes

    private async Task InsertNewAsync(PhoneItem item, bool inChoice, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText =
            @"INSERT INTO Items (ItemId, FileName, MimeType, SizeBytes, ModifiedMs, Generation, TakenMs, State, FirstSeenUtc, Folder, OutsideChoiceUtc)
              VALUES ($id, $name, $mime, $size, $mod, $gen, $taken, 'New', $now, $folder, $outside)";
        BindFacts(command, item);
        command.Parameters.AddWithValue("$folder", (object?)PhoneFolders.Saved(item) ?? DBNull.Value);
        command.Parameters.AddWithValue("$outside", inChoice ? DBNull.Value : Utc(now));
        command.Parameters.AddWithValue("$now", Utc(now));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task ResetChangedAsync(PhoneItem item, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText =
            @"UPDATE Items SET FileName = $name, MimeType = $mime, SizeBytes = $size, ModifiedMs = $mod, Generation = $gen, TakenMs = $taken,
                  Sha256 = NULL, HashedSizeBytes = NULL, HashedModifiedMs = NULL, HashedGeneration = NULL,
                  State = 'New', NotAcceptedReason = NULL, NotAcceptedAtUtc = NULL,
                  UploadPath = NULL, UploadStartedUtc = NULL, LastOffset = 0, Tries = 0, LastProblem = NULL,
                  ConfirmedUtc = NULL, SentByThisPhone = 0, GoneFromPhoneUtc = NULL, WaitingSinceUtc = NULL
              WHERE ItemId = $id";
        BindFacts(command, item);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task UpdateNamesAsync(PhoneItem item, bool wasGone, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        // The generation differs only for a backed-up item outside the choice (ScanRules); the fingerprint's own generation stays the old one.
        command.CommandText = wasGone
            ? "UPDATE Items SET FileName = $name, MimeType = $mime, TakenMs = $taken, Generation = $gen, GoneFromPhoneUtc = NULL WHERE ItemId = $id"
            : "UPDATE Items SET FileName = $name, MimeType = $mime, TakenMs = $taken, Generation = $gen WHERE ItemId = $id";
        command.Parameters.AddWithValue("$id", item.Id);
        command.Parameters.AddWithValue("$gen", (object?)item.Generation ?? DBNull.Value);
        command.Parameters.AddWithValue("$name", item.FileName);
        command.Parameters.AddWithValue("$mime", item.MimeType);
        command.Parameters.AddWithValue("$taken", (object?)item.TakenUnixMs ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Writes down where the item is now and whether the choice takes it (task 5.2c). Nothing is written when both are as before. An item
    /// that is now outside forgets its half upload, exactly like an item that is gone; its state (Confirmed too) and its fingerprint stay.
    /// </summary>
    private async Task UpdatePlaceAsync(BackupItemInfo row, PhoneItem item, bool inChoice, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var folder = PhoneFolders.Saved(item);
        if (row.Folder == folder && row.IsOutsideChoice == !inChoice)
        {
            return;
        }

        await using var command = _connection.CreateCommand();
        command.CommandText = inChoice
            ? "UPDATE Items SET Folder = $folder, OutsideChoiceUtc = NULL WHERE ItemId = $id"
            : $"UPDATE Items SET Folder = $folder, OutsideChoiceUtc = COALESCE(OutsideChoiceUtc, $now), {ForgetUpload} WHERE ItemId = $id";
        command.Parameters.AddWithValue("$folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", row.ItemId);
        if (!inChoice)
        {
            command.Parameters.AddWithValue("$now", Utc(now));
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task ClearGoneAsync(string itemId, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE Items SET GoneFromPhoneUtc = NULL WHERE ItemId = $id";
        command.Parameters.AddWithValue("$id", itemId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task MarkGoneAsync(BackupItemInfo row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // An upload of a file that is gone cannot go on. The fingerprint stays (if the item comes back unchanged, nothing is read again).
        await using var command = _connection.CreateCommand();
        command.CommandText = row.State == BackupItemState.Uploading
            ? $@"UPDATE Items SET GoneFromPhoneUtc = $now, UploadPath = NULL, UploadStartedUtc = NULL, LastOffset = 0,
                     State = CASE WHEN {FingerprintIsValid} THEN 'Hashed' ELSE 'New' END
                 WHERE ItemId = $id"
            : "UPDATE Items SET GoneFromPhoneUtc = $now WHERE ItemId = $id";
        command.Parameters.AddWithValue("$now", Utc(now));
        command.Parameters.AddWithValue("$id", row.ItemId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void BindFacts(SqliteCommand command, PhoneItem item)
    {
        command.Parameters.AddWithValue("$id", item.Id);
        command.Parameters.AddWithValue("$name", item.FileName);
        command.Parameters.AddWithValue("$mime", item.MimeType);
        command.Parameters.AddWithValue("$size", item.SizeBytes);
        command.Parameters.AddWithValue("$mod", item.ModifiedUnixMs);
        command.Parameters.AddWithValue("$gen", (object?)item.Generation ?? DBNull.Value);
        command.Parameters.AddWithValue("$taken", (object?)item.TakenUnixMs ?? DBNull.Value);
    }

    // ---------------------------------------------------------------- private: reading and helpers

    private async Task<IReadOnlyList<BackupItemInfo>> ReadItemsAsync(BackupItemState? state, bool includeGone, CancellationToken cancellationToken)
    {
        var where = new List<string>();
        if (state is not null)
        {
            where.Add("State = $state");
        }

        if (!includeGone)
        {
            where.Add(InTheBackup);
        }

        await using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM Items" +
            (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
            " ORDER BY ModifiedMs DESC, ItemId";
        if (state is not null)
        {
            command.Parameters.AddWithValue("$state", state.Value.ToString());
        }

        var items = new List<BackupItemInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadItem(reader));
        }

        return items;
    }

    private static BackupItemInfo ReadItem(SqliteDataReader r)
    {
        return new BackupItemInfo(
            ItemId: r.GetString(0),
            FileName: r.GetString(1),
            MimeType: r.GetString(2),
            SizeBytes: r.GetInt64(3),
            ModifiedMs: r.GetInt64(4),
            Generation: NullableLong(r, 5),
            Sha256: NullableString(r, 6),
            HashedSizeBytes: NullableLong(r, 7),
            HashedModifiedMs: NullableLong(r, 8),
            HashedGeneration: NullableLong(r, 9),
            State: Enum.Parse<BackupItemState>(r.GetString(10)),
            NotAcceptedReason: NullableString(r, 11) is { } reason ? Enum.Parse<NotAcceptedReason>(reason) : null,
            NotAcceptedAtUtc: NullableDate(r, 12),
            UploadPath: NullableString(r, 13),
            UploadStartedUtc: NullableDate(r, 14),
            LastOffset: r.GetInt64(15),
            Tries: r.GetInt32(16),
            LastProblem: NullableString(r, 17),
            FirstSeenUtc: ParseDate(r.GetString(18)),
            ConfirmedUtc: NullableDate(r, 19),
            SentByThisPhone: r.GetInt64(20) != 0,
            GoneFromPhoneUtc: NullableDate(r, 21),
            TakenMs: NullableLong(r, 22),
            Folder: NullableString(r, 23),
            OutsideChoiceUtc: NullableDate(r, 24));
    }

    private static long? NullableLong(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);

    private static string? NullableString(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static DateTimeOffset? NullableDate(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : ParseDate(r.GetString(i));

    // Dates are saved as text like 2026-12-11T10:15:30.1234567+00:00 (sortable, and it reads back to the same moment).
    private static string Utc(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseDate(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private async Task UpdateOneAsync(string sql, string itemId, CancellationToken cancellationToken, Action<SqliteCommand>? bind)
    {
        await InGateAsync(async () =>
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$id", itemId);
            bind?.Invoke(command);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return 0;
        }, cancellationToken);
    }

    // The connection is used by one caller at a time.
    private async Task<T> InGateAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await work();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> ReadMetaAsync(string key, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Meta WHERE Key = $key";
        command.Parameters.AddWithValue("$key", key);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    private async Task WriteMetaAsync(string key, string value, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = "INSERT INTO Meta (Key, Value) VALUES ($key, $value) ON CONFLICT(Key) DO UPDATE SET Value = $value";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<long> ScalarLongAsync(string sql, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    // ---------------------------------------------------------------- schema

    // Everything here is ONE transaction. An upgrade that is interrupted (the app is killed, the battery dies, an error) leaves the file exactly
    // as it was, still with its old layout number, and the next start does the whole upgrade again.
    private static async Task CreateOrCheckSchemaAsync(
        SqliteConnection connection, DateTimeOffset now, Action? afterUpgradeStep, CancellationToken cancellationToken)
    {
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        await ExecuteAsync(connection, "CREATE TABLE IF NOT EXISTS Meta (Key TEXT NOT NULL PRIMARY KEY, Value TEXT NOT NULL)", cancellationToken);

        await using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT Value FROM Meta WHERE Key = $key";
            read.Parameters.AddWithValue("$key", SchemaVersionKey);
            var saved = await read.ExecuteScalarAsync(cancellationToken) as string;

            if (saved is null)
            {
                await ExecuteAsync(connection, CreateTablesSql, cancellationToken);
                await using var write = connection.CreateCommand();
                write.CommandText = "INSERT INTO Meta (Key, Value) VALUES ($key, $value)";
                write.Parameters.AddWithValue("$key", SchemaVersionKey);
                write.Parameters.AddWithValue("$value", SchemaVersion.ToString(CultureInfo.InvariantCulture));
                await write.ExecuteNonQueryAsync(cancellationToken);
            }
            else if (int.Parse(saved, CultureInfo.InvariantCulture) > SchemaVersion)
            {
                throw new InvalidOperationException(
                    $"The backup list was written by a newer version of the app (layout {saved}); this version reads layout {SchemaVersion}.");
            }
            else if (int.Parse(saved, CultureInfo.InvariantCulture) is var layout && layout < SchemaVersion)
            {
                // An older layout only lacks columns: every row keeps its state and fingerprint.
                var steps = new List<string>();
                if (layout < 2)
                {
                    steps.Add("ALTER TABLE Items ADD COLUMN TakenMs INTEGER NULL"); // layout 1 (task 3.7) had no "date taken"
                }

                if (layout < 3)
                {
                    // Layout 2 (task 3.8) had no folder and no backup choice: every row is inside the choice until the next scan.
                    steps.Add("ALTER TABLE Items ADD COLUMN Folder TEXT NULL");
                    steps.Add("ALTER TABLE Items ADD COLUMN OutsideChoiceUtc TEXT NULL");
                }

                // Layout 3 (task 5.2) did not know who started a run (always the person) and since when a photo waits. Nobody knows that now, so
                // it counts from today: an update never makes the app say at once "not backed up for 5 days".
                steps.Add($"ALTER TABLE Runs ADD COLUMN StartedBy TEXT NOT NULL DEFAULT '{nameof(Engine.RunStarter.ByHand)}'");
                steps.Add("ALTER TABLE Items ADD COLUMN WaitingSinceUtc TEXT NULL");
                steps.Add($"UPDATE Items SET WaitingSinceUtc = '{Utc(now)}' WHERE {IsWaiting}");
                foreach (var step in steps)
                {
                    await ExecuteAsync(connection, step, cancellationToken);
                    afterUpgradeStep?.Invoke();
                }

                await using var write = connection.CreateCommand();
                write.CommandText = "UPDATE Meta SET Value = $value WHERE Key = $key";
                write.Parameters.AddWithValue("$key", SchemaVersionKey);
                write.Parameters.AddWithValue("$value", SchemaVersion.ToString(CultureInfo.InvariantCulture));
                await write.ExecuteNonQueryAsync(cancellationToken);
                afterUpgradeStep?.Invoke();
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private const string CreateTablesSql = @"
CREATE TABLE Items (
    ItemId            TEXT    NOT NULL PRIMARY KEY,
    FileName          TEXT    NOT NULL,
    MimeType          TEXT    NOT NULL,
    SizeBytes         INTEGER NOT NULL,
    ModifiedMs        INTEGER NOT NULL,
    Generation        INTEGER NULL,
    Sha256            TEXT    NULL,
    HashedSizeBytes   INTEGER NULL,
    HashedModifiedMs  INTEGER NULL,
    HashedGeneration  INTEGER NULL,
    State             TEXT    NOT NULL,
    NotAcceptedReason TEXT    NULL,
    NotAcceptedAtUtc  TEXT    NULL,
    UploadPath        TEXT    NULL,
    UploadStartedUtc  TEXT    NULL,
    LastOffset        INTEGER NOT NULL DEFAULT 0,
    Tries             INTEGER NOT NULL DEFAULT 0,
    LastProblem       TEXT    NULL,
    FirstSeenUtc      TEXT    NOT NULL,
    ConfirmedUtc      TEXT    NULL,
    SentByThisPhone   INTEGER NOT NULL DEFAULT 0,
    GoneFromPhoneUtc  TEXT    NULL,
    TakenMs           INTEGER NULL,
    Folder            TEXT    NULL,
    OutsideChoiceUtc  TEXT    NULL,
    WaitingSinceUtc   TEXT    NULL
);
CREATE INDEX IX_Items_State ON Items (State);
CREATE INDEX IX_Items_Sha256 ON Items (Sha256);
CREATE TABLE Runs (
    RunId          INTEGER PRIMARY KEY AUTOINCREMENT,
    ServerId       TEXT    NOT NULL,
    UserName       TEXT    NOT NULL,
    StartedUtc     TEXT    NOT NULL,
    EndedUtc       TEXT    NULL,
    Result         TEXT    NULL,
    Message        TEXT    NULL,
    ItemsConfirmed INTEGER NOT NULL DEFAULT 0,
    ItemsUploaded  INTEGER NOT NULL DEFAULT 0,
    BytesSent      INTEGER NOT NULL DEFAULT 0,
    StartedBy      TEXT    NOT NULL DEFAULT 'ByHand'
);";

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await _connection.DisposeAsync();
        }
        finally
        {
            _gate.Release();
        }
    }
}
