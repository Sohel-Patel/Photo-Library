using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Setup;

public static class SetupModeSetup
{
    /// <summary>What both modes need for the setup wizard: the restart flag, the drives and the storage step.</summary>
    public static IServiceCollection AddPhotoLibrarySetupBasics(this IServiceCollection services, ServerMode mode)
    {
        services.AddSingleton(mode);
        services.AddSingleton<ServerRestart>();
        services.TryAddSingleton(DriveSource.Real); // tests register fake disks
        services.AddSingleton<StorageChoiceService>();
        return services;
    }

    /// <summary>
    /// Setup mode: only what the storage step needs. No storage folder, no database, no login, no jobs.
    /// The log goes to the console only (there is no logs folder yet).
    /// </summary>
    public static IServiceCollection AddPhotoLibrarySetupMode(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);

        // The wizard shows the password rule already in setup mode.
        services.AddSingleton<IValidateOptions<AuthOptions>, AuthOptionsValidator>();
        services.AddOptions<AuthOptions>()
            .Bind(configuration.GetSection(AuthOptions.SectionName))
            .ValidateOnStart();
        return services;
    }
}
