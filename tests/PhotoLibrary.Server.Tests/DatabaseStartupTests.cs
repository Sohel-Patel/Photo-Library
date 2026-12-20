using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Core.Assets;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Tests;

public sealed class DatabaseStartupTests : IDisposable
{
    private readonly string _storageRoot = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        // SQLite keeps closed connections in a pool, which keeps the file open.
        // Close them, or Windows will not let us delete the test folder.
        SqliteConnection.ClearAllPools();

        // A file can stay "in use" for a moment after the server stopped: delete again a few times (see TempFolder).
        PhotoLibrary.Core.Tests.TempFolder.DeleteWithRetries(_storageRoot);
    }

    [Fact]
    public async Task Database_file_is_created_on_start()
    {
        await using var factory = StartServer();

        Assert.True(File.Exists(Path.Combine(_storageRoot, "data", "library.db")));
    }

    [Fact]
    public async Task Database_uses_WAL_mode()
    {
        await using var factory = StartServer();

        var journalMode = await RunSqlAsync(factory, "PRAGMA journal_mode;");

        Assert.Equal("wal", journalMode);
    }

    [Fact]
    public async Task All_migrations_are_applied_on_start()
    {
        await using var factory = StartServer();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();

        var pending = await db.Database.GetPendingMigrationsAsync();
        var applied = await db.Database.GetAppliedMigrationsAsync();

        Assert.Empty(pending);
        Assert.Contains(applied, name => name.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Assets")]
    [InlineData("Devices")]
    [InlineData("RefreshTokens")]
    [InlineData("ServerSettings")]
    [InlineData("AspNetUsers")]
    public async Task Database_has_table(string tableName)
    {
        await using var factory = StartServer();

        var found = await RunSqlAsync(factory, $"SELECT name FROM sqlite_master WHERE type = 'table' AND name = '{tableName}';");

        Assert.Equal(tableName, found);
    }

    [Theory]
    [InlineData("IX_Assets_OwnerId_DeletedAtUtc_TakenAtLocal")] // timeline buckets and pages
    [InlineData("IX_Assets_ThumbStatus_Type_UploadedAtUtc")]    // thumbnail job
    public async Task Database_has_index(string indexName)
    {
        await using var factory = StartServer();

        var found = await RunSqlAsync(factory, $"SELECT name FROM sqlite_master WHERE type = 'index' AND name = '{indexName}';");

        Assert.Equal(indexName, found);
    }

    [Fact]
    public async Task Restarting_the_server_keeps_the_data()
    {
        await using (var first = StartServer())
        {
            using var scope = first.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
            db.ServerSettings.Add(new ServerSetting { Key = "ServerName", Value = "Home photos" });
            await db.SaveChangesAsync();
        }

        await using (var second = StartServer())
        {
            using var scope = second.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
            var setting = await db.ServerSettings.SingleAsync(s => s.Key == "ServerName");

            Assert.Equal("Home photos", setting.Value);
        }
    }

    [Fact]
    public async Task Same_photo_twice_for_same_owner_is_rejected()
    {
        await using var factory = StartServer();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
        var user = new AppUser { Id = Guid.NewGuid(), UserName = "test" };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        db.Assets.Add(NewAsset(user.Id, sha256: "abc123"));
        await db.SaveChangesAsync();
        db.Assets.Add(NewAsset(user.Id, sha256: "abc123")); // same file again

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task InviteCodeHash_IsUnique()
    {
        await using var factory = StartServer();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
        db.Invites.Add(NewInvite("same-hash"));
        await db.SaveChangesAsync();
        db.Invites.Add(NewInvite("same-hash")); // a second invite with the same code hash

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Invite_KeepsAllItsFields()
    {
        await using var factory = StartServer();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
        var invite = NewInvite("hash-1");
        invite.Label = "Mum";
        invite.UsedAtUtc = invite.CreatedAtUtc.AddMinutes(5);
        invite.UsedByUserId = Guid.NewGuid();
        db.Invites.Add(invite);
        await db.SaveChangesAsync();

        var saved = await db.Invites.AsNoTracking().SingleAsync(i => i.Id == invite.Id);

        Assert.Equal("Mum", saved.Label);
        Assert.Equal(invite.UsedAtUtc, saved.UsedAtUtc);
        Assert.Equal(invite.UsedByUserId, saved.UsedByUserId);
        Assert.Null(saved.CancelledAtUtc);
    }

    [Fact]
    public async Task Model_and_migrations_match()
    {
        await using var factory = StartServer();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();

        // Fails if someone changed an entity but forgot to run "dotnet ef migrations add".
        Assert.False(db.Database.HasPendingModelChanges());
    }

    /// <summary>Starts an in-memory server on the test's storage root.</summary>
    private WebApplicationFactory<Program> StartServer()
    {
        var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
        });
        factory.CreateClient().Dispose(); // starts the server (and creates the database)
        return factory;
    }

    /// <summary>Runs one SQL command straight on the database file and returns the first value.</summary>
    private static async Task<string?> RunSqlAsync(WebApplicationFactory<Program> factory, string sql)
    {
        using var scope = factory.Services.CreateScope();
        var connectionString = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>().Database.GetConnectionString();

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (string?)await command.ExecuteScalarAsync();
    }

    private static Invite NewInvite(string codeHash) => new()
    {
        Id = Guid.NewGuid(),
        CreatedByUserId = Guid.NewGuid(),
        CodeHash = codeHash,
        CreatedAtUtc = DateTime.UtcNow,
        ExpiresAtUtc = DateTime.UtcNow.AddMinutes(60),
    };

    private static Asset NewAsset(Guid ownerId, string sha256) => new()
    {
        Id = Guid.NewGuid(),
        OwnerId = ownerId,
        Sha256 = sha256,
        OriginalFileName = "IMG_0001.jpg",
        RelativePath = $"library/test/2026/12/{Guid.NewGuid():N}.jpg",
        Type = AssetType.Photo,
        MimeType = "image/jpeg",
        SizeBytes = 1000,
        TakenAtUtc = DateTime.UtcNow,
        TakenAtLocal = DateTime.Now,
        TakenAtSource = DateSource.Exif,
        ThumbStatus = ThumbStatus.Pending,
        UploadedAtUtc = DateTime.UtcNow,
    };
}
