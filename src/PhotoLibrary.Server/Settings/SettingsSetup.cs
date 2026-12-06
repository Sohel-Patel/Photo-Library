namespace PhotoLibrary.Server.Settings;

public static class SettingsSetup
{
    /// <summary>Registers <see cref="ServerSettingsService"/>. Normal mode only: it needs the database.</summary>
    public static IServiceCollection AddPhotoLibrarySettings(this IServiceCollection services)
    {
        services.AddScoped<ServerSettingsService>();
        return services;
    }
}
