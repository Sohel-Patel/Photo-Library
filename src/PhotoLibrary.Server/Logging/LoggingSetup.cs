using System.Reflection;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Setup;
using Serilog;

namespace PhotoLibrary.Server.Logging;

public static class LoggingSetup
{
    /// <summary>File name pattern; Serilog adds the date, e.g. photolibrary-20261205.log.</summary>
    public const string LogFileName = "photolibrary-.log";

    private const long MaxLogFileBytes = 50L * 1024 * 1024;
    private const int KeepLogFiles = 31;

    /// <summary>File name pattern of the small start-up log (Serilog adds the date).</summary>
    public const string StartupLogFileName = "startup-.log";

    // The start-up log stays small: it only says how the server started and why it stopped.
    private const long MaxStartupLogFileBytes = 2L * 1024 * 1024;
    private const int KeepStartupLogFiles = 7;

    /// <summary>
    /// A simple logger, used only until the host is built and when start-up fails
    /// (for example a bad config), so those errors are still printed.
    /// With a folder (the installed Windows service: %ProgramData%\PhotoLibrary\logs) it also writes a small file
    /// log there: it is the one place that works when the library disk is missing. The folder is made when needed;
    /// if it cannot be written, the console log still works.
    /// </summary>
    public static Serilog.ILogger CreateStartupLogger(string? startupLogFolder = null)
    {
        var configuration = new LoggerConfiguration().WriteTo.Console();
        if (!string.IsNullOrWhiteSpace(startupLogFolder))
        {
            configuration.WriteTo.File(
                Path.Combine(startupLogFolder, StartupLogFileName),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: KeepStartupLogFiles,
                fileSizeLimitBytes: MaxStartupLogFileBytes,
                rollOnFileSizeLimit: true,
                shared: true); // an old and a new process may overlap for a moment when the service restarts
        }

        return configuration.CreateLogger();
    }

    /// <summary>
    /// Replaces the default ASP.NET Core logging with Serilog: console plus rolling files
    /// in &lt;StorageRoot&gt;/logs. Log levels come from the "Serilog" section of the config.
    /// </summary>
    public static IServiceCollection AddPhotoLibraryLogging(this IServiceCollection services)
    {
        // The logger is built from the service provider, so it uses the final config
        // (including test overrides) and the validated StorageRoot.
        services.AddSerilog(
            (sp, logger) =>
            {
                logger
                    .ReadFrom.Configuration(sp.GetRequiredService<IConfiguration>())
                    .Enrich.FromLogContext()
                    .Enrich.With<SignatureRedactor>() // never write file link signatures to the log
                    .WriteTo.Console();

                var logsFolder = TryGetLogsFolder(sp);
                if (logsFolder is not null)
                {
                    logger.WriteTo.File(
                        Path.Combine(logsFolder, LogFileName),
                        rollingInterval: RollingInterval.Day,
                        retainedFileCountLimit: KeepLogFiles,
                        fileSizeLimitBytes: MaxLogFileBytes,
                        rollOnFileSizeLimit: true);
                }
            },
            // Each host keeps its own logger and does not replace the static Log.Logger.
            // This keeps the start-up logger for fatal errors and lets tests run several servers.
            preserveStaticLogger: true);

        return services;
    }

    // ASP.NET Core creates the logger while it builds the host, before the start-up checks run.
    // If the settings are invalid, we log to the console only and let the start-up check
    // (ValidateOnStart) report the clear error, instead of failing here.
    // In setup mode there is no storage folder (no StorageLayout): console only.
    private static string? TryGetLogsFolder(IServiceProvider sp)
    {
        try
        {
            return sp.GetService<StorageLayout>()?.Logs;
        }
        catch (OptionsValidationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes one line with the main settings when the server has started, then where to open it on the phone
    /// (for example "Open http://192.168.1.20:5080 on your phone").
    /// </summary>
    public static void LogStartupInfo(this WebApplication app, ServerMode mode)
    {
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            var options = app.Services.GetRequiredService<IOptions<PhotoLibraryOptions>>().Value;
            if (mode.IsSetupMode)
            {
                var configFile = app.Services.GetRequiredService<ConfigFileInfo>().Path;
                app.Logger.LogInformation(
                    "PhotoLibrary {Version} started in setup mode: no StorageRoot yet. Port: {Port}, Config file: {ConfigFile}, Environment: {Environment}",
                    AppVersion.Full, options.Port, configFile, app.Environment.EnvironmentName);
                app.Logger.LogWarning(
                    "Setup needed: open http://localhost:{Port} in a browser to choose the storage folder and create the admin account",
                    options.Port);
            }
            else if (mode.IsLibraryNotFound)
            {
                app.Logger.LogWarning(
                    "PhotoLibrary {Version} started in \"library not found\" mode: the folder {StorageRoot} is not the right library, so nothing is opened. Port: {Port}, Environment: {Environment}",
                    AppVersion.Full, options.StorageRoot, options.Port, app.Environment.EnvironmentName);
            }
            else
            {
                app.Logger.LogInformation(
                    "PhotoLibrary {Version} started. StorageRoot: {StorageRoot}, Port: {Port}, Environment: {Environment}",
                    AppVersion.Full, options.StorageRoot, options.Port, app.Environment.EnvironmentName);
            }

            // Tests can register their own adapter list; the real server reads the adapters of this computer.
            var readAdapters = app.Services.GetService<Func<IReadOnlyList<NetworkAdapterInfo>>>()
                ?? (() => PhoneAddresses.ReadAdapters());
            foreach (var line in PhoneAddresses.DescribeForLog(readAdapters(), options.Port, options.ListenOnNetwork))
            {
                app.Logger.LogInformation("{NetworkInfo}", line);
            }
        });
    }
}
