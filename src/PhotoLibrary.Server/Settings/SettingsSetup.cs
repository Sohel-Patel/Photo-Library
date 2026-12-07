namespace PhotoLibrary.Server.Settings;

public static class SettingsSetup
{
    /// <summary>
    /// Registers <see cref="ServerSettingsService"/> and the start-up step that makes the server's id.
    /// Normal mode only: it needs the database. Call it after <c>AddPhotoLibraryDatabase</c>: hosted services start in
    /// the order they were added, and the id can only be saved once the database is ready.
    /// </summary>
    public static IServiceCollection AddPhotoLibrarySettings(this IServiceCollection services)
    {
        services.AddScoped<ServerSettingsService>();
        services.AddHostedService<ServerIdHostedService>();
        return services;
    }
}

/// <summary>
/// Runs once at start-up, right after the database is ready and before the web server takes requests: makes the server's
/// random id if this library has none yet. A library that is copied to another computer takes its id with it.
/// </summary>
internal sealed class ServerIdHostedService(IServiceScopeFactory scopeFactory, ILogger<ServerIdHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ServerSettingsService>();
        var hadId = await settings.GetServerIdAsync(cancellationToken) is not null;
        var id = await settings.EnsureServerIdAsync(cancellationToken);
        if (!hadId)
        {
            logger.LogInformation("New library: the server got its id {ServerId}", id);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
