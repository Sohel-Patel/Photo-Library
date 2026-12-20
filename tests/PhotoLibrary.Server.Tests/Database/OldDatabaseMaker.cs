using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Tests.Database;

/// <summary>
/// Makes a database like the one of release 0.1.0: only the migrations up to <see cref="LastOldMigration"/>, plus a few
/// made-up rows. The file <c>TestData/library-0.1.0.db</c> is made by this class ONCE (see <c>OldDatabaseFileTests</c>) and checked in.
/// </summary>
internal static class OldDatabaseMaker
{
    /// <summary>The last migration of release 0.1.0.</summary>
    public const string LastOldMigration = "20261210164452_AddDeletedFingerprints";

    public static readonly Guid AdminId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid MemberId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid DeviceId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>Where the checked-in file is, next to the test program.</summary>
    public static string CheckedInFile => Path.Combine(AppContext.BaseDirectory, "TestData", "library-0.1.0.db");

    public static async Task MakeAsync(string path, CancellationToken cancellationToken = default)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        var options = new DbContextOptionsBuilder<PhotoLibraryDbContext>().UseSqlite(ConnectionString(path)).Options;
        await using (var db = new PhotoLibraryDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(LastOldMigration, cancellationToken);
        }

        await using (var connection = new SqliteConnection(ConnectionString(path)))
        {
            await connection.OpenAsync(cancellationToken);
            await Seed(connection, cancellationToken);
            // One single file (no -wal file next to it), so it can be checked in.
            await Run(connection, "PRAGMA journal_mode=DELETE;", cancellationToken);
        }

        SqliteConnection.ClearAllPools();
    }

    public static string ConnectionString(string path) =>
        new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

    private static async Task Seed(SqliteConnection c, CancellationToken ct)
    {
        const string day = "2026-12-10 10:00:00";

        await Run(c, "INSERT INTO AspNetRoles (Id, Name, NormalizedName) VALUES ('aaaaaaaa-0000-0000-0000-000000000001', 'Admin', 'ADMIN')", ct);
        await Run(c, $"""
            INSERT INTO AspNetUsers (Id, UserName, NormalizedUserName, PasswordHash, SecurityStamp, ConcurrencyStamp,
                EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount, QuotaBytes)
            VALUES ('{AdminId:D}', 'anna', 'ANNA', 'made-up-hash-1', 'stamp-1', 'concurrency-1', 0, 0, 0, 1, 0, NULL),
                   ('{MemberId:D}', 'ben', 'BEN', 'made-up-hash-2', 'stamp-2', 'concurrency-2', 0, 0, 0, 1, 2, 5000000000)
            """, ct);
        await Run(c, $"INSERT INTO AspNetUserRoles (UserId, RoleId) VALUES ('{AdminId:D}', 'aaaaaaaa-0000-0000-0000-000000000001')", ct);
        await Run(c, $"INSERT INTO Devices (Id, UserId, Name, CreatedAtUtc, LastSyncUtc) VALUES ('{DeviceId:D}', '{AdminId:D}', 'Made-up phone', '{day}', NULL)", ct);
        await Run(c, $"""
            INSERT INTO RefreshTokens (Id, DeviceId, TokenHash, CreatedAtUtc, ExpiresUtc, RevokedUtc)
            VALUES ('44444444-4444-4444-4444-444444444444', '{DeviceId:D}', 'made-up-refresh-hash', '{day}', '2027-01-10 10:00:00', NULL)
            """, ct);
        await Run(c, $"""
            INSERT INTO PairingCodes (Id, UserId, CodeHash, CreatedAtUtc, ExpiresAtUtc, UsedAtUtc, CancelledAtUtc, DeviceId)
            VALUES ('55555555-5555-5555-5555-555555555555', '{AdminId:D}', 'made-up-pairing-code-hash', '{day}', '2026-12-10 10:05:00', '2026-12-10 10:01:00', NULL, '{DeviceId:D}')
            """, ct);
        await Run(c, $"""
            INSERT INTO Assets (Id, OwnerId, Sha256, OriginalFileName, RelativePath, Type, MimeType, SizeBytes, Width, Height,
                TakenAtUtc, TakenAtLocal, TakenAtSource, ThumbStatus, ThumbVersion, IsFavorite, SourceDeviceId, UploadedAtUtc, DeletedAtUtc)
            VALUES ('66666666-6666-6666-6666-666666666666', '{AdminId:D}', 'made-up-sha-1', 'IMG_0001.jpg', 'library/anna/2026/12/IMG_0001.jpg',
                    'Photo', 'image/jpeg', 1234, 400, 300, '{day}', '{day}', 'Exif', 'Ready', 1, 1, '{DeviceId:D}', '{day}', NULL),
                   ('77777777-7777-7777-7777-777777777777', '{AdminId:D}', 'made-up-sha-2', 'IMG_0002.jpg', 'library/anna/2026/12/IMG_0002.jpg',
                    'Photo', 'image/jpeg', 2345, NULL, NULL, '{day}', '{day}', 'FileDate', 'Pending', 0, 0, NULL, '{day}', '2026-12-11 10:00:00')
            """, ct);
        await Run(c, $"INSERT INTO DeletedFingerprints (OwnerId, Sha256, DeletedAtUtc) VALUES ('{AdminId:D}', 'made-up-sha-gone', '{day}')", ct);
        await Run(c, "INSERT INTO ServerSettings (Key, Value) VALUES ('ServerName', 'Made-up home')", ct);
    }

    private static async Task Run(SqliteConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }
}
