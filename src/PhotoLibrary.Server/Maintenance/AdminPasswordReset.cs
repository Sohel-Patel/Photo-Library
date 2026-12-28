using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Library;
using PhotoLibrary.Server.WindowsService;

namespace PhotoLibrary.Server.Maintenance;

/// <summary>
/// Task 4.10d: <c>PhotoLibrary.Server.exe reset-admin-password</c>, the way back in when the admin password (and the recovery code)
/// is lost. It works only on the server PC (it reads this PC's config file and opens the database file directly; it has no network
/// part) and only for an Administrator. It shows the admin's user name, asks for the new password twice (hidden), checks it with the
/// server's own rules, makes one safety copy of the database, then changes ONLY the admin's row and its refresh tokens in one
/// transaction (<see cref="AdminSignOut"/>). It works while the service runs (SQLite WAL) or is stopped. A missing library, a damaged
/// database or a database of another version is only reported: nothing is written then. It never starts a web server.
/// </summary>
public static class AdminPasswordReset
{
    /// <summary>The first argument that starts the reset instead of the server.</summary>
    public const string Command = "reset-admin-password";

    /// <summary>
    /// Debug builds only: the visual check 4.10 runs the reset without Administrator rights and types into a pipe. Refused unless the
    /// config file is inside a <c>.local</c> folder (the checks' own temp folders); a Release build does not know it at all.
    /// </summary>
    public const string PretendAdministratorSwitch = "--pretend-administrator";

    public const int Done = 0;
    public const int NotChanged = 1;
    public const int HandedToAdministratorWindow = 2;
    public const int LibraryProblem = 3;
    public const int DatabaseProblem = 4;
    public const int NotAdministrator = 5;
    public const int DatabaseBusy = 6;

    private const int PasswordTries = 3;

    /// <summary>The setting that says how many seconds the reset waits for a busy database (default 30).</summary>
    public const string BusyTimeoutSetting = "ResetBusyTimeoutSeconds";

    /// <summary>The real program: the real console and PC.</summary>
    public static Task<int> RunAsync(string[] args)
    {
        // Ctrl+C ends the program at once. The change is ONE transaction, so before its commit nothing was changed.
        Console.CancelKeyPress += (_, _) => Console.WriteLine(Environment.NewLine + ResetTexts.Cancelled);
        return RunAsync(args, new SystemResetConsole(), new SystemResetMachine(), TimeProvider.System, CancellationToken.None);
    }

    public static async Task<int> RunAsync(
        string[] args, IResetConsole console, IResetMachine machine, TimeProvider time, CancellationToken cancellationToken)
    {
        var settings = args.Where(a => a != Command && a != PretendAdministratorSwitch).ToArray();
        console.WriteLine("PhotoLibrary - reset the admin password");
        console.WriteLine();

        var builder = WebApplication.CreateBuilder(WindowsServiceSetup.CreateOptions(settings));
        var configFile = builder.AddPhotoLibraryConfiguration(settings).Path;

        var pretend = args.Contains(PretendAdministratorSwitch);
        if (pretend && !PretendIsAllowed(configFile))
        {
            console.WriteLine($"{PretendAdministratorSwitch} is only for the developer's checks. Nothing was changed.");
            return NotChanged;
        }

        if (!pretend && !machine.IsAdministrator)
        {
            // Only from a real window: a program that reads a pipe (a script, a check) never gets a UAC prompt.
            if (console.IsInteractive && machine.TryStartAsAdministrator(args))
            {
                console.WriteLine("A new window was opened as Administrator. Go on there.");
                return HandedToAdministratorWindow;
            }

            console.WriteLine(ResetTexts.NotAdministrator);
            return NotAdministrator;
        }

        if (!pretend && !console.IsInteractive)
        {
            console.WriteLine(ResetTexts.NotInteractive);
            return NotChanged;
        }

        var storageRoot = ConfigurationSetup.ResolveStorageRoot(builder.Configuration[nameof(PhotoLibraryOptions.StorageRoot)] ?? "", builder.Environment);
        console.WriteLine($"Config file:     {configFile}");
        if (string.IsNullOrWhiteSpace(storageRoot))
        {
            console.WriteLine();
            console.WriteLine(ResetTexts.SetupNotFinished);
            return NotChanged;
        }

        console.WriteLine($"Library folder:  {storageRoot}");
        var isInstalledServer = string.IsNullOrWhiteSpace(builder.Configuration[ConfigFileLocator.SettingName]);
        if (isInstalledServer)
        {
            console.WriteLine(ResetTexts.ServiceLine(machine.ServiceState()));
        }

        console.WriteLine();

        // 1. The library: read only (never LibraryStartCheck.RunAsync, which can make folders and a marker).
        var library = await LibraryStartCheck.EvaluateAsync(storageRoot, builder.Configuration[nameof(PhotoLibraryOptions.LibraryId)], cancellationToken);
        if (library.Decision.IsRefusal)
        {
            var words = LibraryProblemTexts.Describe(library.Decision, library.Facts, storageRoot, recheckSeconds: 30);
            console.WriteLine(words.Headline);
            console.WriteLine(words.Explanation);
            console.WriteLine(ResetTexts.NothingChanged);
            return LibraryProblem;
        }

        var layout = new StorageLayout(storageRoot);
        if (!File.Exists(layout.DatabaseFile))
        {
            console.WriteLine(ResetTexts.SetupNotFinished);
            return NotChanged;
        }

        // 2. The database: read only.
        var auth = new AuthOptions();
        builder.Configuration.GetSection(AuthOptions.SectionName).Bind(auth);
        var authProblems = new AuthOptionsValidator().Validate(null, auth);
        if (authProblems.Failed)
        {
            console.WriteLine($"The settings are not right: {authProblems.FailureMessage}");
            console.WriteLine(ResetTexts.NothingChanged);
            return NotChanged;
        }

        // How long to wait for the running server when it is writing (30 s; the tests make it short).
        var busySeconds = Math.Clamp(builder.Configuration.GetValue(BusyTimeoutSetting, 30), 1, 300);
        var check = await CheckDatabaseAsync(layout, busySeconds, cancellationToken);
        if (check.Problem is { } problem)
        {
            console.WriteLine(problem);
            console.WriteLine(ResetTexts.NothingChanged);
            if (check.ExitCode == DatabaseProblem)
            {
                console.WriteLine(ResetTexts.Backups(layout.BackupsDb));
            }

            return check.ExitCode;
        }

        if (check.Admins.Count == 0)
        {
            console.WriteLine("There is no admin account. Open the setup page in the browser to make one.");
            console.WriteLine(ResetTexts.NothingChanged);
            return NotChanged;
        }

        var admin = check.Admins[0];
        if (check.Admins.Count > 1)
        {
            console.WriteLine("There is more than one admin account:");
            for (var i = 0; i < check.Admins.Count; i++)
            {
                console.WriteLine($"  {i + 1}. {check.Admins[i].UserName}");
            }

            console.Write("Type the number of the account: ");
            if (!int.TryParse(console.ReadLine(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1 || number > check.Admins.Count)
            {
                console.WriteLine(ResetTexts.Cancelled);
                return NotChanged;
            }

            admin = check.Admins[number - 1];
        }

        console.WriteLine($"The admin account is:  {admin.UserName}");
        console.WriteLine();

        // 3. The new password, twice, with the server's own rules.
        await using var services = BuildServices(layout, auth, busySeconds);
        var password = await AskPasswordAsync(console, services, auth.MinPasswordLength);
        if (password is null)
        {
            return NotChanged;
        }

        // 4. One safety copy, then ONE transaction.
        int ended;
        try
        {
            await DatabaseBackup.CreateAsync(layout, time.GetUtcNow().UtcDateTime, cancellationToken);
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var user = await db.Users.SingleAsync(u => u.Id == admin.Id, cancellationToken);
            ended = await AdminSignOut.SetNewPasswordAsync(db, hasher, user, password, time.GetUtcNow().UtcDateTime, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6) // SQLITE_BUSY, SQLITE_LOCKED
        {
            console.WriteLine(ResetTexts.Busy);
            return DatabaseBusy;
        }
        finally
        {
            SqliteConnection.ClearAllPools(); // no file of the library stays open after the reset
        }

        // 5. The log, never the password.
        var line = $"The admin password of '{admin.UserName}' was reset on this PC by the Windows user '{machine.UserName}'. All its logins were signed out ({ended} refresh tokens ended).";
        await WriteLogAsync(layout, time, line, cancellationToken);
        machine.WriteEventLog(line);

        console.WriteLine($"Done. The admin password of '{admin.UserName}' is changed.");
        console.WriteLine("All logins of the admin account were signed out. Browsers that are still open end within a minute.");
        var port = builder.Configuration.GetValue<int?>(nameof(PhotoLibraryOptions.Port));
        if (port is not null)
        {
            console.WriteLine($"Log in at http://localhost:{port}/ with the new password.");
        }

        console.WriteLine("Photos, family accounts and settings were not changed.");
        console.WriteLine("Then make a new recovery code on the Password page and write it down.");
        PressEnter(console);
        return Done;
    }

    private static bool PretendIsAllowed(string configFile)
    {
#if DEBUG
        var parts = Path.GetFullPath(configFile).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Contains(".local", StringComparer.OrdinalIgnoreCase);
#else
        _ = configFile;
        return false; // a Release build (the installer's) never pretends
#endif
    }

    /// <summary>An admin account as the reset shows it.</summary>
    internal sealed record AdminAccount(Guid Id, string UserName);

    private sealed record DatabaseCheck(string? Problem, int ExitCode, IReadOnlyList<AdminAccount> Admins);

    /// <summary>Opens the database READ ONLY: is it whole, is it of this program's version, who is the admin.</summary>
    private static async Task<DatabaseCheck> CheckDatabaseAsync(StorageLayout layout, int busySeconds, CancellationToken cancellationToken)
    {
        var latest = LatestMigration();
        try
        {
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = layout.DatabaseFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = busySeconds,
            }.ToString());
            await connection.OpenAsync(cancellationToken);

            await using (var quick = connection.CreateCommand())
            {
                quick.CommandText = "PRAGMA quick_check;";
                var answer = (await quick.ExecuteScalarAsync(cancellationToken))?.ToString();
                if (!string.Equals(answer, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return new DatabaseCheck(ResetTexts.Damaged, DatabaseProblem, []);
                }
            }

            string? newest;
            await using (var history = connection.CreateCommand())
            {
                history.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1;";
                newest = (await history.ExecuteScalarAsync(cancellationToken))?.ToString();
            }

            var compare = string.CompareOrdinal(newest, latest);
            if (compare < 0)
            {
                return new DatabaseCheck(ResetTexts.OlderDatabase, NotChanged, []);
            }

            if (compare > 0)
            {
                return new DatabaseCheck(ResetTexts.NewerDatabase, NotChanged, []);
            }

            var admins = new List<AdminAccount>();
            await using (var read = connection.CreateCommand())
            {
                read.CommandText =
                    "SELECT u.Id, u.UserName FROM AspNetUsers u JOIN AspNetUserRoles ur ON ur.UserId = u.Id JOIN AspNetRoles r ON r.Id = ur.RoleId " +
                    "WHERE r.Name = $role ORDER BY u.UserName;";
                read.Parameters.AddWithValue("$role", Roles.Admin);
                await using var reader = await read.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    admins.Add(new AdminAccount(Guid.Parse(reader.GetString(0)), reader.GetString(1)));
                }
            }

            return new DatabaseCheck(null, Done, admins);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            return new DatabaseCheck(ResetTexts.Busy, DatabaseBusy, []);
        }
        catch (SqliteException)
        {
            return new DatabaseCheck(ResetTexts.Damaged, DatabaseProblem, []); // "file is not a database", a missing table, ...
        }
        catch (FormatException)
        {
            return new DatabaseCheck(ResetTexts.Damaged, DatabaseProblem, []);
        }
    }

    /// <summary>The newest migration this program knows (the database must have exactly this one).</summary>
    internal static string LatestMigration()
    {
        using var db = new PhotoLibraryDbContext(new DbContextOptionsBuilder<PhotoLibraryDbContext>().UseSqlite("Data Source=:memory:").Options);
        return db.Database.GetMigrations().Last();
    }

    /// <summary>The database (read-write, waits up to 30 s for the running server) and Identity with the server's own rules.</summary>
    private static ServiceProvider BuildServices(StorageLayout layout, AuthOptions auth, int busySeconds)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<PhotoLibraryDbContext>(options => options.UseSqlite(new SqliteConnectionStringBuilder
        {
            DataSource = layout.DatabaseFile,
            Mode = SqliteOpenMode.ReadWrite, // never makes a new file
            Pooling = false,
            DefaultTimeout = busySeconds,
        }.ToString()));
        services.AddIdentityCore<AppUser>(identity => IdentityRules.Configure(identity, auth))
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<PhotoLibraryDbContext>();
        return services.BuildServiceProvider();
    }

    private static async Task<string?> AskPasswordAsync(IResetConsole console, ServiceProvider services, int minLength)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        for (var attempt = 1; attempt <= PasswordTries; attempt++)
        {
            console.Write($"New password (at least {minLength} characters): ");
            var first = console.ReadHidden();
            if (first is null)
            {
                console.WriteLine(ResetTexts.Cancelled);
                return null;
            }

            console.Write("New password again:                   ");
            var second = console.ReadHidden();
            if (second is null)
            {
                console.WriteLine(ResetTexts.Cancelled);
                return null;
            }

            if (!string.Equals(first, second, StringComparison.Ordinal))
            {
                console.WriteLine("The two passwords are not the same. Try again.");
                continue;
            }

            var problems = new List<string>();
            if (first.Length > AuthOptionsValidator.MaxPasswordLength)
            {
                problems.Add($"Passwords must be at most {AuthOptionsValidator.MaxPasswordLength} characters.");
            }

            foreach (var validator in users.PasswordValidators)
            {
                var judged = await validator.ValidateAsync(users, new AppUser(), first);
                problems.AddRange(judged.Errors.Select(e => e.Description));
            }

            if (problems.Count == 0)
            {
                return first;
            }

            console.WriteLine(string.Join(" ", problems) + " Try again.");
        }

        console.WriteLine($"No password was accepted after {PasswordTries} tries. {ResetTexts.NothingChanged}");
        return null;
    }

    private static async Task WriteLogAsync(StorageLayout layout, TimeProvider time, string line, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(layout.Logs);
            var now = time.GetLocalNow();
            var file = Path.Combine(layout.Logs, $"admin-reset-{now:yyyyMMdd}.log");
            await File.AppendAllTextAsync(file, $"{now:yyyy-MM-dd HH:mm:ss zzz} {line}{Environment.NewLine}", cancellationToken);
        }
        catch (IOException)
        {
            // The Event Log line has the same words; the password is changed either way.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void PressEnter(IResetConsole console)
    {
        if (console.IsInteractive)
        {
            console.WriteLine("Press Enter to close this window.");
            console.ReadLine();
        }
    }
}

/// <summary>The words of the reset (task 4.10d), in one place for the tests and the README.</summary>
public static class ResetTexts
{
    public const string NothingChanged = "Nothing was changed.";
    public const string Cancelled = "Cancelled. Nothing was changed.";
    public const string NotAdministrator = "Only an Administrator of this PC can reset the admin password. Nothing was changed.";
    public const string NotInteractive = "Run this in a window and type the password there. Nothing was changed.";
    public const string SetupNotFinished = "The setup is not finished. Open the setup page in the browser.";
    public const string Damaged = "The database looks damaged.";
    public const string OlderDatabase = "Start the server once so it can update the database, then run this again.";
    public const string NewerDatabase = "This program is older than the server. Use the one from the installed program folder.";
    public const string Busy = "The database is busy. Wait a minute and run this again. Nothing was changed.";

    /// <summary>What the reset says about the Windows service. Only for the installed server's own config file (not with <c>--ConfigFile</c>).</summary>
    public static string ServiceLine(string? state) => state switch
    {
        "running" => "The server (Windows service) is running. You do not need to stop it.",
        "stopped" => "The server (Windows service) is stopped.",
        _ => "The server is not installed as a Windows service on this PC.",
    };

    public static string Backups(string folder) =>
        $"The server keeps daily copies of the database in {folder}. See \"Your photo library was not found\" in the README.";
}
