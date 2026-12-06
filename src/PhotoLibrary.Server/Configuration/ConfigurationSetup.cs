using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Configuration;

public static class ConfigurationSetup
{
    /// <summary>
    /// Adds the config sources and registers <see cref="PhotoLibraryOptions"/>.
    /// Order of sources (a later one wins):
    /// 1. appsettings.json, 2. appsettings.{Environment}.json (added by ASP.NET Core),
    /// 3. the OS config file, 4. PHOTOLIBRARY_ environment variables, 5. command line.
    /// </summary>
    public static WebApplicationBuilder AddPhotoLibraryConfiguration(this WebApplicationBuilder builder, string[] args)
    {
        builder.Configuration
            .AddJsonFile(ConfigFileLocator.GetPath(), optional: true, reloadOnChange: false)
            .AddEnvironmentVariables(PhotoLibraryOptions.EnvironmentPrefix)
            .AddCommandLine(args);

        builder.Services.AddSingleton<IValidateOptions<PhotoLibraryOptions>, PhotoLibraryOptionsValidator>();
        builder.Services.AddOptions<PhotoLibraryOptions>()
            .Bind(builder.Configuration)
            .ValidateOnStart();

        // Development only: allow a relative StorageRoot (e.g. "../../.devdata") and resolve it
        // against the project folder. Installed servers must use an absolute path.
        if (builder.Environment.IsDevelopment())
        {
            var contentRoot = builder.Environment.ContentRootPath;
            builder.Services.PostConfigure<PhotoLibraryOptions>(options =>
            {
                if (!string.IsNullOrWhiteSpace(options.StorageRoot) && !Path.IsPathFullyQualified(options.StorageRoot))
                {
                    options.StorageRoot = Path.GetFullPath(options.StorageRoot, contentRoot);
                }
            });
        }

        // Kestrel listens on the configured port. ListenOnNetwork true: on all network interfaces (so phones on the
        // home network can reach it); false: on this computer only. Reading the validated options means a bad port
        // is reported clearly.
        builder.Services.AddOptions<KestrelServerOptions>()
            .Configure<IOptions<PhotoLibraryOptions>>((kestrel, options) =>
            {
                if (options.Value.ListenOnNetwork)
                {
                    kestrel.ListenAnyIP(options.Value.Port);
                }
                else
                {
                    kestrel.ListenLocalhost(options.Value.Port);
                }
            });

        return builder;
    }
}
