using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.DevDataConvert;

namespace PhotoLibrary.DevDataConvert.Tests;

/// <summary>The one-time conversion of the dev library, on made-up copies in the temp folder (never on .devdata).</summary>
public sealed class DevDataConverterTests
{
    private static Task<ConvertResult> RunAsync(FakeDevData fake, ConvertOptions? options = null) =>
        new DevDataConverter(new StringWriter()).RunAsync(options ?? fake.Options(), CancellationToken.None);

    [Fact]
    public async Task Convert_MakesTheBackupFirst()
    {
        using var fake = await FakeDevData.CreateAsync();
        var before = await fake.AllCountsAsync();

        var result = await RunAsync(fake);

        Assert.Equal(ConvertStatus.Converted, result.Status);
        Assert.NotNull(result.BackupFile);
        Assert.True(File.Exists(result.BackupFile));
        Assert.StartsWith(fake.BackupFolder, result.BackupFile, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Directory.GetFiles(fake.BackupFolder)); // one single file: no -wal or -shm next to it

        // The copy still holds the OLD state: the same row counts as before, and the dev user is still the admin.
        var copy = new SqliteConnectionStringBuilder { DataSource = result.BackupFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        await using var connection = new SqliteConnection(copy);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM AspNetUsers";
        Assert.Equal(before["AspNetUsers"], Convert.ToInt64(await command.ExecuteScalarAsync()));
        command.CommandText = "SELECT COUNT(*) FROM AspNetUsers u JOIN AspNetUserRoles ur ON ur.UserId = u.Id JOIN AspNetRoles r ON r.Id = ur.RoleId WHERE r.Name = 'Admin' AND u.UserName = 'devuser'";
        Assert.Equal(1L, Convert.ToInt64(await command.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task Convert_NoBackup_NoChange()
    {
        using var fake = await FakeDevData.CreateAsync();
        var before = await fake.AllCountsAsync();
        // A FILE where the folder ".local" must be, so the backup folder cannot be made.
        await File.WriteAllTextAsync(Path.Combine(fake.RepoRoot, ".local"), "in the way");

        await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(fake));

        Assert.Equal(before, await fake.AllCountsAsync());
        Assert.Equal(1, await fake.AdminCountAsync("devuser"));
    }

    [Fact]
    public async Task Convert_DevUserBecomesMember_KeepsEveryPhoto()
    {
        using var fake = await FakeDevData.CreateAsync();
        var oldHash = await fake.ReadPasswordHashAsync("devuser");
        var files = fake.FileContents();

        await RunAsync(fake);

        Assert.Equal(0, await fake.AdminCountAsync("devuser"));
        Assert.Equal(1L, await fake.QueryAsync<long>(
            "SELECT COUNT(*) FROM AspNetUsers u JOIN AspNetUserRoles ur ON ur.UserId = u.Id JOIN AspNetRoles r ON r.Id = ur.RoleId WHERE r.Name = 'User' AND u.UserName = 'devuser'"));
        Assert.Equal(3L, await fake.QueryAsync<long>($"SELECT COUNT(*) FROM Assets WHERE OwnerId = '{FakeDevData.DevUserId.ToString().ToUpperInvariant()}'"));
        Assert.Equal(4L, await fake.CountAsync("Assets"));
        Assert.Equal(oldHash, await fake.ReadPasswordHashAsync("devuser")); // same password
        Assert.Equal(1L, await fake.CountAsync("Devices")); // its phone stays
        Assert.Equal(files, fake.FileContents()); // no file of library or thumbs touched
    }

    [Fact]
    public async Task Convert_EndsTheOldLoginsOfTheDevUser_AndOnlyThose()
    {
        using var fake = await FakeDevData.CreateAsync();

        await RunAsync(fake);

        Assert.Equal(0L, await fake.QueryAsync<long>("SELECT COUNT(*) FROM RefreshTokens WHERE RevokedUtc IS NULL"));
        Assert.Equal(1L, await fake.CountAsync("RefreshTokens")); // the row is kept, only ended
    }

    [Fact]
    public async Task Convert_MakesExactlyOneNewAdmin()
    {
        using var fake = await FakeDevData.CreateAsync();

        await RunAsync(fake);

        Assert.Equal(3L, await fake.CountAsync("AspNetUsers"));
        Assert.Equal(1L, await fake.QueryAsync<long>(
            "SELECT COUNT(*) FROM AspNetUsers u JOIN AspNetUserRoles ur ON ur.UserId = u.Id JOIN AspNetRoles r ON r.Id = ur.RoleId WHERE r.Name = 'Admin'"));
        Assert.Equal(1, await fake.AdminCountAsync(FakeDevData.AdminName));
        Assert.Equal(0L, await fake.QueryAsync<long>($"SELECT COUNT(*) FROM Assets WHERE OwnerId = (SELECT Id FROM AspNetUsers WHERE UserName = '{FakeDevData.AdminName}')"));
    }

    [Fact]
    public async Task Convert_NewAdmin_LogsInWithTheDevPassword()
    {
        using var fake = await FakeDevData.CreateAsync();

        await RunAsync(fake);

        var hash = await fake.ReadPasswordHashAsync(FakeDevData.AdminName);
        var hasher = new PasswordHasher<AppUser>();
        var admin = new AppUser { UserName = FakeDevData.AdminName };
        Assert.NotEqual(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(admin, hash, FakeDevData.DevPassword));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(admin, hash, "another-password"));
    }

    [Fact]
    public async Task Convert_ChangesNothingButAccountsRolesAndLogins()
    {
        using var fake = await FakeDevData.CreateAsync();
        var before = await fake.AllCountsAsync();

        await RunAsync(fake);

        var after = await fake.AllCountsAsync();
        foreach (var (table, count) in before)
        {
            if (!DevDataConverter.TablesThatMayChange.Contains(table))
            {
                Assert.True(count == after[table], $"The table {table} changed");
            }
        }
    }

    [Fact]
    public async Task Convert_IsAllOrNothing()
    {
        using var fake = await FakeDevData.CreateAsync();
        var before = await fake.AllCountsAsync();
        // Making the new admin fails, AFTER the dev user's role and logins were already changed inside the transaction.
        await fake.ExecuteAsync("CREATE TRIGGER no_new_users BEFORE INSERT ON AspNetUsers BEGIN SELECT RAISE(ABORT, 'test: no new users'); END;");

        await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(fake));

        Assert.Equal(before, await fake.AllCountsAsync());
        Assert.Equal(1, await fake.AdminCountAsync("devuser")); // still the admin: the role change was undone
        Assert.Equal(1L, await fake.QueryAsync<long>("SELECT COUNT(*) FROM RefreshTokens WHERE RevokedUtc IS NULL")); // the login was not ended
    }

    [Fact]
    public async Task Convert_SecondRun_ChangesNothing()
    {
        using var fake = await FakeDevData.CreateAsync();
        await RunAsync(fake);
        var counts = await fake.AllCountsAsync();
        var backups = Directory.GetFiles(fake.BackupFolder).Length;

        var second = await RunAsync(fake);

        Assert.Equal(ConvertStatus.AlreadyConverted, second.Status);
        Assert.Null(second.BackupFile);
        Assert.Equal(counts, await fake.AllCountsAsync());
        Assert.Equal(backups, Directory.GetFiles(fake.BackupFolder).Length); // not even a new backup copy
    }

    [Fact]
    public async Task Convert_RefusesWhileTheServerRuns()
    {
        using var fake = await FakeDevData.CreateAsync();
        var before = await fake.AllCountsAsync();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var refusal = await Assert.ThrowsAsync<ConvertRefusedException>(() => RunAsync(fake, fake.Options(port)));

            Assert.Contains("dev server is running", refusal.Message);
        }
        finally
        {
            listener.Stop();
        }

        Assert.Equal(before, await fake.AllCountsAsync());
        Assert.False(Directory.Exists(fake.BackupFolder)); // refused before the backup
    }

    [Fact]
    public async Task Convert_RefusesWhileAnotherProgramHoldsTheDatabase()
    {
        using var fake = await FakeDevData.CreateAsync();
        await using var other = new SqliteConnection(FakeDevData.ConnectionString(fake.DatabaseFile));
        await other.OpenAsync();
        await using var hold = other.CreateCommand();
        hold.CommandText = "BEGIN IMMEDIATE;"; // a writer, like a running server in the middle of a save
        await hold.ExecuteNonQueryAsync();

        await Assert.ThrowsAsync<ConvertRefusedException>(() => RunAsync(fake));

        hold.CommandText = "ROLLBACK;";
        await hold.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Convert_RefusesAnotherFolder()
    {
        using var fake = await FakeDevData.CreateAsync();
        using var other = await FakeDevData.CreateAsync();
        var options = fake.Options() with { DevDataFolder = other.DevDataFolder };

        var refusal = await Assert.ThrowsAsync<ConvertRefusedException>(() => RunAsync(fake, options));

        Assert.Contains("only converts the dev library of this repository", refusal.Message);
        Assert.Equal(1, await other.AdminCountAsync("devuser")); // the other folder is untouched
    }

    [Fact]
    public async Task Convert_RefusesBeforeTheMigration()
    {
        using var fake = await FakeDevData.CreateAsync(migrated: false);

        var refusal = await Assert.ThrowsAsync<ConvertRefusedException>(() => RunAsync(fake));

        Assert.Contains("migration", refusal.Message);
        Assert.False(Directory.Exists(fake.BackupFolder));
        Assert.Equal(0L, await fake.CountAsync("AspNetUsers")); // the old database was not touched
    }

    [Fact]
    public async Task Convert_RefusesANewAdminNameThatAnotherAccountAlreadyHas()
    {
        using var fake = await FakeDevData.CreateAsync();
        var options = fake.Options() with { AdminUserName = "OtherMember" }; // the same as "othermember", only the case differs

        await Assert.ThrowsAsync<ConvertRefusedException>(() => RunAsync(fake, options));

        Assert.Equal(1, await fake.AdminCountAsync("devuser"));
        Assert.False(Directory.Exists(fake.BackupFolder));
    }

    [Fact]
    public async Task Convert_RefusesWhenTheDevUserIsNotTheOnlyAdmin()
    {
        using var fake = await FakeDevData.CreateAsync();
        await fake.ExecuteAsync("INSERT INTO AspNetUserRoles (UserId, RoleId) SELECT u.Id, r.Id FROM AspNetUsers u, AspNetRoles r WHERE u.UserName = 'othermember' AND r.Name = 'Admin'");

        await Assert.ThrowsAsync<ConvertRefusedException>(() => RunAsync(fake));
        Assert.False(Directory.Exists(fake.BackupFolder));
    }
}
