using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Accounts;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.DevDataConvert;

/// <summary>The tool refused to run (or to go on). Nothing was changed. The text says why and what to do.</summary>
public sealed class ConvertRefusedException(string message) : Exception(message);

/// <summary>What <see cref="DevDataConverter.RunAsync"/> did.</summary>
public enum ConvertStatus
{
    /// <summary>The dev user is now a member and the new admin exists.</summary>
    Converted,

    /// <summary>It was done before. Nothing was changed, not even a backup copy was made.</summary>
    AlreadyConverted,
}

/// <param name="RepoRoot">The repository. The only folder the tool accepts is <c>&lt;RepoRoot&gt;\.devdata</c>.</param>
/// <param name="DevDataFolder">The folder to convert. Must be exactly <c>&lt;RepoRoot&gt;\.devdata</c>.</param>
/// <param name="DevUserName">The dev user (PL_DEV_USER): the admin of the old dev library, who owns its photos.</param>
/// <param name="AdminUserName">The new admin (PL_DEV_ADMIN_USER).</param>
/// <param name="Password">The dev password (PL_DEV_PASSWORD). The new admin gets it. Never printed.</param>
/// <param name="DevServerPort">The port of the dev server. Nothing may answer there.</param>
public sealed record ConvertOptions(string RepoRoot, string DevDataFolder, string DevUserName, string AdminUserName, string Password, int DevServerPort);

public sealed record ConvertResult(ConvertStatus Status, string? BackupFile);

/// <summary>
/// The one-time conversion of the dev library (docs/tasks/4.6-phase-4c-overview.md, sub-step 4.6c). In this order:
/// 1 refuse unless it is safe (right folder, the dev server stopped, the database free, the 4.6a migration there, the expected accounts),
/// 2 make and CHECK a backup copy of the database (no copy, no change),
/// 3 in ONE transaction: the dev user loses the Admin role and its refresh tokens end, a new admin is made with the dev password
/// (through ASP.NET Core Identity, the same hashing as the server); nothing else may change,
/// 4 compare the row counts and the file lists of <c>library</c> and <c>thumbs</c> before and after.
/// </summary>
public sealed class DevDataConverter(TextWriter output)
{
    /// <summary>The tables the conversion may change: the accounts, their roles and the logins of the dev user.</summary>
    internal static readonly string[] TablesThatMayChange = ["AspNetUsers", "AspNetUserRoles", "AspNetRoles", "RefreshTokens"];

    private const string MigrationName = "AddFamilyAccounts";
    private const int FallbackMinPasswordLength = 8;
    private const int FallbackPort = 5080;

    /// <summary>The folder of the backup copies: <c>&lt;repo&gt;\.local\devdata-backup</c>.</summary>
    public static string BackupFolderOf(string repoRoot) => Path.Combine(Path.GetFullPath(repoRoot), ".local", "devdata-backup");

    /// <summary>The port of the dev server, read from the server's own settings file (never typed in here).</summary>
    public static int ReadDevServerPort(string repoRoot) =>
        ReadServerSetting(repoRoot, root => root.TryGetProperty("Port", out var port) ? port.GetInt32() : null) ?? FallbackPort;

    private static int? ReadServerSetting(string repoRoot, Func<JsonElement, int?> read)
    {
        var file = Path.Combine(repoRoot, "src", "PhotoLibrary.Server", "appsettings.json");
        if (!File.Exists(file))
        {
            return null;
        }

        using var json = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return read(json.RootElement);
    }

    private static int ReadMinPasswordLength(string repoRoot) =>
        ReadServerSetting(repoRoot, root =>
            root.TryGetProperty("Auth", out var auth) && auth.TryGetProperty("MinPasswordLength", out var length) ? length.GetInt32() : null)
        ?? FallbackMinPasswordLength;

    public async Task<ConvertResult> RunAsync(ConvertOptions options, CancellationToken cancellationToken)
    {
        // ---- 1. Is it safe? Every refusal happens before anything is written. ----
        var repoRoot = Path.GetFullPath(options.RepoRoot);
        var expectedFolder = Path.Combine(repoRoot, ".devdata");
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.DevDataFolder)), expectedFolder, StringComparison.OrdinalIgnoreCase))
        {
            throw new ConvertRefusedException($"This tool only converts the dev library of this repository ({expectedFolder}). It was given another folder.");
        }

        if (!Directory.Exists(expectedFolder))
        {
            throw new ConvertRefusedException($"There is no dev library at {expectedFolder}.");
        }

        var layout = new StorageLayout(expectedFolder);
        if (!File.Exists(layout.DatabaseFile))
        {
            throw new ConvertRefusedException($"There is no database at {layout.DatabaseFile}.");
        }

        if (await IsAnsweringAsync(options.DevServerPort, cancellationToken))
        {
            throw new ConvertRefusedException(
                $"Something answers on port {options.DevServerPort}: the dev server is running. Stop it, then run this tool again.");
        }

        await EnsureDatabaseIsFreeAsync(layout.DatabaseFile, cancellationToken);
        await EnsureMigrationIsThereAsync(layout.DatabaseFile, cancellationToken);

        var admins = await ReadAdminNamesAsync(layout.DatabaseFile, cancellationToken);
        var devUserExists = await UserExistsAsync(layout.DatabaseFile, options.DevUserName, cancellationToken);
        if (!devUserExists)
        {
            throw new ConvertRefusedException("The dev user (PL_DEV_USER) does not exist in this database. Nothing was changed.");
        }

        var devIsAdmin = admins.Any(name => Same(name, options.DevUserName));
        var newAdminIsAdmin = admins.Any(name => Same(name, options.AdminUserName));
        if (!devIsAdmin && newAdminIsAdmin && admins.Count == 1)
        {
            output.WriteLine("Already converted: the dev user is a member and the new admin exists. Nothing was changed (no backup was made).");
            return new ConvertResult(ConvertStatus.AlreadyConverted, null);
        }

        if (!devIsAdmin || admins.Count != 1)
        {
            throw new ConvertRefusedException(
                "Expected the dev user to be the ONLY admin of this database, but it is not. Nothing was changed. Look at the accounts by hand.");
        }

        if (Same(options.DevUserName, options.AdminUserName))
        {
            throw new ConvertRefusedException("PL_DEV_ADMIN_USER must be a different name from PL_DEV_USER.");
        }

        var existingNames = await ReadAllUserNamesAsync(layout.DatabaseFile, cancellationToken);
        if (MemberNameRules.Check(options.AdminUserName, options.DevUserName, existingNames) is { } problem)
        {
            throw new ConvertRefusedException($"The new admin name cannot be used: {MemberNameRules.MessageFor(problem)}");
        }

        var minLength = ReadMinPasswordLength(repoRoot);
        if (options.Password.Length < minLength)
        {
            throw new ConvertRefusedException($"The dev password (PL_DEV_PASSWORD) is shorter than the server's minimum ({minLength} characters).");
        }

        // ---- 2. The backup copy. No checked copy, no change. ----
        var countsBefore = await CountRowsAsync(layout.DatabaseFile, cancellationToken);
        var filesBefore = ListFiles(layout);
        var backup = await MakeBackupAsync(repoRoot, layout.DatabaseFile, countsBefore, cancellationToken);
        output.WriteLine($"Backup copy made and checked: {backup}");

        // ---- 3. The conversion, all or nothing. ----
        var countsAfter = await ConvertAsync(layout.DatabaseFile, options, countsBefore, minLength, cancellationToken);

        // ---- 4. The proof. ----
        var filesAfter = ListFiles(layout);
        PrintCounts(countsBefore, countsAfter);
        var sameFiles = filesBefore.SequenceEqual(filesAfter);
        output.WriteLine($"Files in library and thumbs: {filesBefore.Count} before, {filesAfter.Count} after, {(sameFiles ? "the same files" : "DIFFERENT")}.");
        if (!sameFiles)
        {
            throw new InvalidOperationException("The files of library or thumbs differ after the conversion. The tool never touches them: look at this by hand.");
        }

        output.WriteLine($"Converted: the dev user is now a member (keeps its photos, password and phones; its old logins are ended); the new admin '{options.AdminUserName}' has the dev password.");
        return new ConvertResult(ConvertStatus.Converted, backup);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // the conversion

    private async Task<IReadOnlyDictionary<string, long>> ConvertAsync(
        string databaseFile, ConvertOptions options, IReadOnlyDictionary<string, long> countsBefore, int minPasswordLength, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<PhotoLibraryDbContext>(builder => builder.UseSqlite(new SqliteConnectionStringBuilder { DataSource = databaseFile, Pooling = false }.ToString()));
        services.AddIdentityCore<AppUser>(identity =>
            {
                // The same rules as the server (AuthSetup): only the length counts, and a name may hold a space.
                identity.Password.RequiredLength = minPasswordLength;
                identity.Password.RequireDigit = false;
                identity.Password.RequireLowercase = false;
                identity.Password.RequireUppercase = false;
                identity.Password.RequireNonAlphanumeric = false;
                identity.Password.RequiredUniqueChars = 1;
                identity.User.AllowedUserNameCharacters += " ";
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<PhotoLibraryDbContext>();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var devUser = await users.FindByNameAsync(options.DevUserName)
            ?? throw new InvalidOperationException("The dev user disappeared.");

        // The dev user becomes a normal member (the same role a new member gets from an invite).
        if (!await roles.RoleExistsAsync(Roles.User))
        {
            Require(await roles.CreateAsync(new IdentityRole<Guid>(Roles.User)), "make the User role");
        }

        Require(await users.RemoveFromRoleAsync(devUser, Roles.Admin), "take the Admin role from the dev user");
        Require(await users.AddToRoleAsync(devUser, Roles.User), "give the dev user the User role");

        // Without this the old admin tokens (refresh tokens that name the Admin role) would go on working until they expire.
        var ended = await db.RefreshTokens
            .Where(token => token.RevokedUtc == null && db.Devices.Any(device => device.Id == token.DeviceId && device.UserId == devUser.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(token => token.RevokedUtc, DateTime.UtcNow), cancellationToken);
        output.WriteLine($"Logins of the dev user ended: {ended}");

        // The new admin: made through Identity, so the password is hashed exactly like the server does it.
        var admin = new AppUser { UserName = options.AdminUserName.Trim(), CreatedAtUtc = DateTime.UtcNow };
        Require(await users.CreateAsync(admin, options.Password), "make the new admin");
        if (!await roles.RoleExistsAsync(Roles.Admin))
        {
            Require(await roles.CreateAsync(new IdentityRole<Guid>(Roles.Admin)), "make the Admin role");
        }

        Require(await users.AddToRoleAsync(admin, Roles.Admin), "give the new admin the Admin role");

        // Nothing but accounts, roles and logins may differ. If something else does, the transaction is rolled back (by leaving it uncommitted).
        var inside = await CountRowsAsync(db.Database.GetDbConnection(), db.Database.CurrentTransaction!.GetDbTransaction(), cancellationToken);
        var wrong = inside.Where(pair => !TablesThatMayChange.Contains(pair.Key) && countsBefore.GetValueOrDefault(pair.Key) != pair.Value).Select(pair => pair.Key).ToList();
        if (wrong.Count > 0)
        {
            throw new InvalidOperationException($"The conversion would change {string.Join(", ", wrong)}. Nothing was saved.");
        }

        await transaction.CommitAsync(cancellationToken);
        return await CountRowsAsync(databaseFile, cancellationToken);
    }

    private static void Require(IdentityResult result, string what)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Could not {what}: {string.Join("; ", result.Errors.Select(error => error.Description))}. Nothing was saved.");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // the backup copy

    private static async Task<string> MakeBackupAsync(string repoRoot, string databaseFile, IReadOnlyDictionary<string, long> original, CancellationToken cancellationToken)
    {
        var folder = BackupFolderOf(repoRoot);
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"library-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.db");
        for (var number = 2; File.Exists(target); number++)
        {
            target = Path.Combine(folder, $"library-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{number}.db");
        }

        try
        {
            await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            await using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Pooling = false }.ToString()))
            {
                await source.OpenAsync(cancellationToken);
                await destination.OpenAsync(cancellationToken);
                source.BackupDatabase(destination);

                // One single file (no -wal or -shm next to it), so "put the copy back" is one file copy.
                await using var single = destination.CreateCommand();
                single.CommandText = "PRAGMA journal_mode=DELETE;";
                await single.ExecuteNonQueryAsync(cancellationToken);
            }

            // Open the copy again, as a stranger would, and compare it with the original.
            var copyCounts = await CountRowsAsync(target, cancellationToken);
            if (!SameCounts(original, copyCounts))
            {
                throw new ConvertRefusedException("The backup copy does not have the same row counts as the database. Nothing was changed.");
            }

            await using var check = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            await check.OpenAsync(cancellationToken);
            await using var command = check.CreateCommand();
            command.CommandText = "PRAGMA integrity_check";
            if ((string?)await command.ExecuteScalarAsync(cancellationToken) != "ok")
            {
                throw new ConvertRefusedException("The backup copy failed SQLite's own integrity check. Nothing was changed.");
            }
        }
        catch
        {
            SqliteConnection.ClearAllPools();
            TryDelete(target); // never leave half a copy that looks like a good one
            throw;
        }

        SqliteConnection.ClearAllPools();
        return target;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // reading the database (plain SQL, so it works before the conversion and does not need the migration)

    private static SqliteConnection Open(string file, bool readOnly = true)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file,
            DefaultTimeout = 3, // seconds: a busy database is a refusal, not a long wait
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static async Task EnsureDatabaseIsFreeAsync(string file, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = Open(file, readOnly: false);
            await using var command = connection.CreateCommand();
            command.CommandText = "BEGIN IMMEDIATE; ROLLBACK;";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (SqliteException exception)
        {
            throw new ConvertRefusedException($"The database is in use by another program ({exception.Message}). Stop the dev server, then run this tool again.");
        }
    }

    private static async Task EnsureMigrationIsThereAsync(string file, CancellationToken cancellationToken)
    {
        await using var connection = Open(file);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId LIKE '%\\_' || $name ESCAPE '\\'";
        command.Parameters.AddWithValue("$name", MigrationName);
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) == 0)
        {
            throw new ConvertRefusedException(
                $"The database does not have the migration {MigrationName} yet (task 4.6a). Start the dev server once so it migrates the database, stop it, then run this tool again. This tool never migrates.");
        }
    }

    private static async Task<List<string>> ReadAdminNamesAsync(string file, CancellationToken cancellationToken) =>
        await ReadStringsAsync(
            file,
            "SELECT u.UserName FROM AspNetUsers u JOIN AspNetUserRoles ur ON ur.UserId = u.Id JOIN AspNetRoles r ON r.Id = ur.RoleId WHERE r.Name = 'Admin'",
            cancellationToken);

    private static async Task<List<string>> ReadAllUserNamesAsync(string file, CancellationToken cancellationToken) =>
        await ReadStringsAsync(file, "SELECT UserName FROM AspNetUsers", cancellationToken);

    private static async Task<bool> UserExistsAsync(string file, string name, CancellationToken cancellationToken) =>
        (await ReadAllUserNamesAsync(file, cancellationToken)).Any(existing => Same(existing, name));

    private static async Task<List<string>> ReadStringsAsync(string file, string sql, CancellationToken cancellationToken)
    {
        await using var connection = Open(file);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    internal static async Task<IReadOnlyDictionary<string, long>> CountRowsAsync(string file, CancellationToken cancellationToken)
    {
        await using var connection = Open(file);
        return await CountRowsAsync(connection, null, cancellationToken);
    }

    private static async Task<IReadOnlyDictionary<string, long>> CountRowsAsync(System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction? transaction, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        await using (var list = connection.CreateCommand())
        {
            list.Transaction = transaction;
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' ORDER BY name";
            await using var reader = await list.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                names.Add(reader.GetString(0));
            }
        }

        var counts = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            await using var count = connection.CreateCommand();
            count.Transaction = transaction;
            count.CommandText = $"SELECT COUNT(*) FROM \"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
            counts[name] = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        }

        return counts;
    }

    private static bool SameCounts(IReadOnlyDictionary<string, long> a, IReadOnlyDictionary<string, long> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var other) && other == pair.Value);

    private void PrintCounts(IReadOnlyDictionary<string, long> before, IReadOnlyDictionary<string, long> after)
    {
        output.WriteLine();
        output.WriteLine($"{"Table",-28}{"Before",10}{"After",10}");
        foreach (var name in before.Keys.Union(after.Keys).Order(StringComparer.Ordinal))
        {
            var b = before.GetValueOrDefault(name);
            var a = after.GetValueOrDefault(name);
            output.WriteLine($"{name,-28}{b,10}{a,10}{(a == b ? "" : "   <- changed")}");
        }

        output.WriteLine();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // files and the dev server

    /// <summary>Every file of <c>library</c> and <c>thumbs</c> with its size, sorted. Only listed, never opened for writing.</summary>
    internal static List<string> ListFiles(StorageLayout layout)
    {
        var list = new List<string>();
        foreach (var root in new[] { layout.Library, layout.Thumbs })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                list.Add($"{Path.GetRelativePath(layout.Root, file)}|{new FileInfo(file).Length}");
            }
        }

        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private static async Task<bool> IsAnsweringAsync(int port, CancellationToken cancellationToken)
    {
        foreach (var host in new[] { "127.0.0.1", "::1" })
        {
            using var client = new TcpClient(host.Contains(':', StringComparison.Ordinal) ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await client.ConnectAsync(host, port, timeout.Token);
                return true;
            }
            catch (SocketException)
            {
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
        }

        return false;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
