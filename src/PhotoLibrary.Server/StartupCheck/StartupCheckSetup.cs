namespace PhotoLibrary.Server.StartupCheck;

/// <summary>Registers the startup check.</summary>
public static class StartupCheckSetup
{
    /// <summary>
    /// Call this after <c>AddPhotoLibraryUploads</c> (it uses the upload code, and the database must be ready)
    /// and before <c>AddPhotoLibraryThumbnails</c>, so the check is done before the thumbnail job starts.
    /// </summary>
    public static IServiceCollection AddPhotoLibraryStartupCheck(this IServiceCollection services)
    {
        services.AddSingleton<LeftoverUploadFinisher>();
        services.AddSingleton<MissingRowRepair>();
        services.AddHostedService<StartupCheckHostedService>();
        return services;
    }
}
