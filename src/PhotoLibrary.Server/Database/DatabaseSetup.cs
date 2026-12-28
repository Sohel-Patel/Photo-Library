using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;

namespace PhotoLibrary.Server.Database;

public static class DatabaseSetup
{
    /// <summary>
    /// Registers the database (SQLite file in <c>StorageRoot/data</c>) and creates or upgrades it
    /// when the server starts. Call this after <c>AddPhotoLibraryStorage</c>, so the data folder exists first.
    /// </summary>
    public static IServiceCollection AddPhotoLibraryDatabase(this IServiceCollection services)
    {
        services.AddDbContext<PhotoLibraryDbContext>((sp, options) =>
            options.UseSqlite(DatabaseConnection.Build(sp.GetRequiredService<StorageLayout>())));
        services.AddHostedService<DatabaseInitializerHostedService>();
        services.AddSingleton<DailyDatabaseCopier>();
        services.AddHostedService<DailyDatabaseCopyHostedService>(); // after the initializer: that one makes the start copy
        return services;
    }
}

/// <summary>
/// Runs once at start-up, before the web server accepts requests.
/// If the database cannot be created or upgraded, the server does not start.
/// </summary>
internal sealed class DatabaseInitializerHostedService(
    IServiceScopeFactory scopeFactory,
    StorageLayout layout,
    TimeProvider time,
    ILogger<DatabaseInitializerHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // The safety copy comes BEFORE the migrations. If it cannot be made, the server does not start.
        var copy = await DatabaseBackup.CreateAsync(layout, time.GetUtcNow().UtcDateTime, cancellationToken);
        if (copy is not null)
        {
            logger.LogInformation("Database copied to {BackupFile} before the start-up checks", copy);
        }

        // A DbContext is "scoped" (one per request), so we make our own scope here.
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
        await DatabaseInitializer.InitializeAsync(db, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
