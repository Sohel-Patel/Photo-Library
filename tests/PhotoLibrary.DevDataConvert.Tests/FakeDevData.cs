using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.DevDataConvert;

namespace PhotoLibrary.DevDataConvert.Tests;

/// <summary>
/// A made-up "repository" in the temp folder with a small <c>.devdata</c> like the real one before the conversion:
/// the dev user is the only admin and owns 3 photos; another member owns 1; there is a phone, a login, and a file in
/// <c>library</c> and in <c>thumbs</c>. Deleted when the test ends.
/// </summary>
internal sealed class FakeDevData : IDisposable
{
    public const string DevUser = "devuser";
    public const string DevPassword = "dev-password-1";
    public const string AdminName = "serveradmin";
    public const string OtherMember = "othermember";

    public static readonly Guid DevUserId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid OtherId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

    private FakeDevData(string root) => RepoRoot = root;

    public string RepoRoot { get; }

    public string DevDataFolder => Path.Combine(RepoRoot, ".devdata");

    public string DatabaseFile => Path.Combine(DevDataFolder, "data", "library.db");

    public string BackupFolder => DevDataConverter.BackupFolderOf(RepoRoot);

    public ConvertOptions Options(int? port = null) =>
        new(RepoRoot, DevDataFolder, DevUser, AdminName, DevPassword, port ?? FreePort());

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <param name="migrated">False: the database is the one of release 0.1.0 (without the 4.6a migration).</param>
    public static async Task<FakeDevData> CreateAsync(bool migrated = true)
    {
        var root = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", "convert-" + Guid.NewGuid().ToString("N"));
        var fake = new FakeDevData(root);
        Directory.CreateDirectory(Path.GetDirectoryName(fake.DatabaseFile)!);

        var options = new DbContextOptionsBuilder<PhotoLibraryDbContext>().UseSqlite(ConnectionString(fake.DatabaseFile)).Options;
        await using (var db = new PhotoLibraryDbContext(options))
        {
            if (migrated)
            {
                await db.Database.MigrateAsync();
            }
            else
            {
                await db.GetService<IMigrator>().MigrateAsync("20261210164452_AddDeletedFingerprints");
            }

            if (migrated)
            {
                await fake.SeedAsync(db); // the seed uses the new columns, so an old database stays empty
            }

            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;"); // like the real dev database
        }

        SqliteConnection.ClearAllPools();

        Directory.CreateDirectory(Path.Combine(fake.DevDataFolder, "library", DevUser, "2026", "01"));
        await File.WriteAllBytesAsync(Path.Combine(fake.DevDataFolder, "library", DevUser, "2026", "01", "a.jpg"), [1, 2, 3, 4, 5]);
        Directory.CreateDirectory(Path.Combine(fake.DevDataFolder, "thumbs", "ab"));
        await File.WriteAllBytesAsync(Path.Combine(fake.DevDataFolder, "thumbs", "ab", "a-small.webp"), [9, 8, 7]);
        return fake;
    }

    private async Task SeedAsync(PhotoLibraryDbContext db)
    {
        var hasher = new PasswordHasher<AppUser>();
        var adminRole = new IdentityRole<Guid>("Admin") { Id = Guid.NewGuid(), NormalizedName = "ADMIN" };
        var userRole = new IdentityRole<Guid>("User") { Id = Guid.NewGuid(), NormalizedName = "USER" };
        db.Roles.AddRange(adminRole, userRole);

        var dev = NewUser(DevUserId, DevUser);
        dev.PasswordHash = hasher.HashPassword(dev, DevPassword);
        var other = NewUser(OtherId, OtherMember);
        other.PasswordHash = hasher.HashPassword(other, "other-password-1");
        db.Users.AddRange(dev, other);
        db.UserRoles.AddRange(
            new IdentityUserRole<Guid> { UserId = DevUserId, RoleId = adminRole.Id },
            new IdentityUserRole<Guid> { UserId = OtherId, RoleId = userRole.Id });

        var phone = new Device { Id = Guid.NewGuid(), UserId = DevUserId, Name = "Dev phone", CreatedAtUtc = DateTime.UtcNow };
        db.Devices.Add(phone);
        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            DeviceId = phone.Id,
            TokenHash = "hash-1",
            CreatedAtUtc = DateTime.UtcNow,
            ExpiresUtc = DateTime.UtcNow.AddDays(30),
        });

        for (var i = 0; i < 3; i++)
        {
            db.Assets.Add(NewAsset(DevUserId, DevUser, i));
        }

        db.Assets.Add(NewAsset(OtherId, OtherMember, 0));
        await db.SaveChangesAsync();
    }

    private static AppUser NewUser(Guid id, string name) => new()
    {
        Id = id,
        UserName = name,
        NormalizedUserName = name.ToUpperInvariant(),
        SecurityStamp = Guid.NewGuid().ToString("N"),
        ConcurrencyStamp = Guid.NewGuid().ToString("N"),
    };

    private static Asset NewAsset(Guid owner, string ownerName, int number) => new()
    {
        Id = Guid.NewGuid(),
        OwnerId = owner,
        Sha256 = new string((char)('a' + number), 64),
        OriginalFileName = $"IMG_{number}.jpg",
        RelativePath = $"library/{ownerName}/2026/01/IMG_{number}.jpg",
        MimeType = "image/jpeg",
        SizeBytes = 100 + number,
        TakenAtUtc = new DateTime(2026, 1, 1 + number, 0, 0, 0, DateTimeKind.Utc),
        TakenAtLocal = new DateTime(2026, 1, 1 + number, 0, 0, 0, DateTimeKind.Unspecified),
        UploadedAtUtc = DateTime.UtcNow,
    };

    public static string ConnectionString(string file) => new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString();

    public async Task<T> QueryAsync<T>(string sql)
    {
        await using var connection = new SqliteConnection(ConnectionString(DatabaseFile));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync())!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection(ConnectionString(DatabaseFile));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    public Task<long> CountAsync(string table) => QueryAsync<long>($"SELECT COUNT(*) FROM {table}");

    public Task<long> AdminCountAsync(string userName) => QueryAsync<long>(
        "SELECT COUNT(*) FROM AspNetUsers u JOIN AspNetUserRoles ur ON ur.UserId = u.Id JOIN AspNetRoles r ON r.Id = ur.RoleId " +
        $"WHERE r.Name = 'Admin' AND u.UserName = '{userName}'");

    public async Task<IReadOnlyDictionary<string, long>> AllCountsAsync()
    {
        var counts = new SortedDictionary<string, long>();
        await using var connection = new SqliteConnection(ConnectionString(DatabaseFile));
        await connection.OpenAsync();
        var names = new List<string>();
        await using (var list = connection.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\'";
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                names.Add(reader.GetString(0));
            }
        }

        foreach (var name in names)
        {
            await using var count = connection.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM \"{name}\"";
            counts[name] = Convert.ToInt64(await count.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        }

        return counts;
    }

    public async Task<string> ReadPasswordHashAsync(string userName) => await QueryAsync<string>($"SELECT PasswordHash FROM AspNetUsers WHERE UserName = '{userName}'");

    /// <summary>Every file of library and thumbs with its bytes (as text), to see that nothing was touched.</summary>
    public Dictionary<string, string> FileContents() =>
        new[] { "library", "thumbs" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(DevDataFolder, folder), "*", SearchOption.AllDirectories))
            .ToDictionary(file => Path.GetRelativePath(DevDataFolder, file), file => Convert.ToBase64String(File.ReadAllBytes(file)));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(RepoRoot))
                {
                    Directory.Delete(RepoRoot, recursive: true);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(200);
            }
        }
    }
}
