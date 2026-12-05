using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Server.Storage;

public static class StorageSetup
{
    /// <summary>
    /// Registers <see cref="StorageLayout"/> and creates the storage folders when the server starts.
    /// </summary>
    public static IServiceCollection AddPhotoLibraryStorage(this IServiceCollection services)
    {
        services.AddSingleton(sp => StorageLayout.FromOptions(sp.GetRequiredService<IOptions<PhotoLibraryOptions>>().Value));
        services.AddHostedService<StorageInitializerHostedService>();
        return services;
    }
}

/// <summary>
/// Runs once at start-up, before the web server accepts requests
/// (hosted services start before the server in ASP.NET Core).
/// If the storage root is not usable, the server does not start.
/// </summary>
internal sealed class StorageInitializerHostedService(StorageLayout layout) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        StorageInitializer.EnsureCreatedAsync(layout, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
