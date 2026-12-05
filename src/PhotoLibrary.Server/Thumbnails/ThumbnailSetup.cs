using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Thumbnails;

namespace PhotoLibrary.Server.Thumbnails;

/// <summary>Registers everything that makes thumbnails.</summary>
public static class ThumbnailSetup
{
    public static IServiceCollection AddPhotoLibraryThumbnails(this IServiceCollection services)
    {
        services.AddSingleton<ThumbnailPaths>();
        services.AddSingleton(sp => new ThumbnailGenerator(
            ThumbnailSettings.FromOptions(sp.GetRequiredService<IOptions<PhotoLibraryOptions>>().Value)));
        services.AddScoped<ThumbnailService>();
        services.AddSingleton<ThumbnailJob>();
        services.AddSingleton<ThumbnailSignal>();

        // Registered after the storage set-up, so thumbs/tmp already exists when it starts.
        services.AddHostedService<ThumbnailHostedService>();
        return services;
    }
}
