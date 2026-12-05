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
        return services;
    }
}
