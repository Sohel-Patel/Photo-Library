using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration.CommandLine;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Configuration;

public static class ConfigurationSetup
{
    /// <summary>The dev server's own config file, in the server project folder (git-ignored).</summary>
    public const string DevelopmentConfigFileName = "config.development.json";

    /// <summary>
    /// Chooses the config file. The <c>ConfigFile</c> setting and the PHOTOLIBRARY_CONFIG_FILE variable win. Then, in the
    /// Development environment only, the dev server's own file in the project folder: so the dev server never reads the
    /// real %ProgramData%\PhotoLibrary\config.json of a server installed on the same PC (task 4.1a). Otherwise the machine file.
    /// </summary>
    public static string ResolveConfigFile(
        IHostEnvironment environment, string? configFileSetting, string? overrideVariable, bool isWindows, string commonAppDataFolder)
    {
        if (!string.IsNullOrWhiteSpace(configFileSetting))
        {
            return configFileSetting;
        }

        var developmentConfigFile = environment.IsDevelopment()
            ? Path.Combine(environment.ContentRootPath, DevelopmentConfigFileName)
            : null;
        return ConfigFileLocator.GetPath(isWindows, commonAppDataFolder, overrideVariable, developmentConfigFile);
    }

    /// <summary>
    /// Adds the config sources and registers <see cref="PhotoLibraryOptions"/>.
    /// Order of sources (a later one wins):
    /// 1. appsettings.json, 2. appsettings.{Environment}.json (added by ASP.NET Core),
    /// 3. the OS config file (or the file given with --ConfigFile), 4. PHOTOLIBRARY_ environment variables, 5. command line.
    /// </summary>
    public static ConfigFileInfo AddPhotoLibraryConfiguration(this WebApplicationBuilder builder, string[] args)
    {
        // The command line is already read here (ASP.NET Core adds it first), so "--ConfigFile <path>" works.
        var configFile = ResolveConfigFile(
            builder.Environment,
            builder.Configuration[ConfigFileLocator.SettingName],
            Environment.GetEnvironmentVariable(ConfigFileLocator.OverrideVariable),
            OperatingSystem.IsWindows(),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        var configFileSource = new JsonConfigurationSource { Path = configFile, Optional = true, ReloadOnChange = false };
        configFileSource.ResolveFileProvider(); // a full path: read it from its own folder
        ((IConfigurationBuilder)builder.Configuration).Add(configFileSource);

        builder.Configuration
            .AddEnvironmentVariables(PhotoLibraryOptions.EnvironmentPrefix)
            .AddCommandLine(args);

        var configFileInfo = new ConfigFileInfo(configFile, configFileSource);
        builder.Services.AddSingleton(configFileInfo);

        builder.Services.AddSingleton<IValidateOptions<PhotoLibraryOptions>, PhotoLibraryOptionsValidator>();
        builder.Services.AddOptions<PhotoLibraryOptions>()
            .Bind(builder.Configuration)
            .ValidateOnStart();

        // The time the host gets to stop (a Windows service must stop within what the service manager allows).
        builder.Services.AddOptions<HostOptions>()
            .Configure<IOptions<PhotoLibraryOptions>>((host, options) =>
                host.ShutdownTimeout = TimeSpan.FromSeconds(options.Value.ShutdownTimeoutSeconds));

        // Development only: allow a relative StorageRoot (e.g. "../../.devdata") and resolve it
        // against the project folder. Installed servers must use an absolute path.
        if (builder.Environment.IsDevelopment())
        {
            var environment = builder.Environment;
            builder.Services.PostConfigure<PhotoLibraryOptions>(options =>
                options.StorageRoot = ResolveStorageRoot(options.StorageRoot, environment));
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

        return configFileInfo;
    }

    /// <summary>
    /// The storage folder as the server uses it: in the Development environment a relative path (for example
    /// "../../.devdata") is resolved against the project folder; every other path is kept as it is (the validator
    /// refuses a relative one outside Development).
    /// </summary>
    public static string ResolveStorageRoot(string storageRoot, IHostEnvironment environment) =>
        environment.IsDevelopment() && !string.IsNullOrWhiteSpace(storageRoot) && !Path.IsPathFullyQualified(storageRoot)
            ? Path.GetFullPath(storageRoot, environment.ContentRootPath)
            : storageRoot;
}

/// <summary>The config file this server reads (and the setup wizard writes), and its place among the config sources.</summary>
public sealed class ConfigFileInfo(string path, JsonConfigurationSource source)
{
    /// <summary>Full path of the config file. It may not exist yet.</summary>
    public string Path { get; } = path;

    /// <summary>
    /// True if writing <paramref name="key"/> into the config file changes the value the server reads at its next start:
    /// no later source (environment variable, command line) sets it. Otherwise <paramref name="setBy"/> says where it is set.
    /// </summary>
    public bool Decides(IConfiguration configuration, string key, out string setBy)
    {
        setBy = "";
        if (configuration is not IConfigurationRoot root)
        {
            return true;
        }

        // The last source that has the key wins (the same rule the config system uses).
        var winner = root.Providers.LastOrDefault(provider => provider.TryGet(key, out _));
        if (winner is null || winner is JsonConfigurationProvider configFile && ReferenceEquals(configFile.Source, source))
        {
            return true;
        }

        setBy = winner switch
        {
            EnvironmentVariablesConfigurationProvider => $"an environment variable ({PhotoLibraryOptions.EnvironmentPrefix}{key})",
            CommandLineConfigurationProvider => "the command line",
            JsonConfigurationProvider otherFile => $"the settings file {otherFile.Source.Path}",
            _ => winner.ToString() ?? "another settings source",
        };
        return false;
    }
}
