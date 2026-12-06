namespace PhotoLibrary.Server.Trash;

/// <summary>Registers the trash: move/restore/list, deleting forever, and the background purge.</summary>
public static class TrashSetup
{
    /// <summary>Call after the startup check and before the thumbnail job (hosted services start in this order).</summary>
    public static IServiceCollection AddPhotoLibraryTrash(this IServiceCollection services)
    {
        services.AddScoped<TrashService>();
        services.AddSingleton<TrashSignal>();
        services.AddSingleton<TrashPurger>();
        services.AddHostedService<TrashPurgeHostedService>();
        return services;
    }
}
