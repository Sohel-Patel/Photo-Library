namespace PhotoLibrary.Core.Configuration;

/// <summary>
/// Finds the machine-wide config file written by the installer, the admin or the setup wizard.
/// Windows: %ProgramData%\PhotoLibrary\config.json. Linux and others: /etc/photolibrary/config.json.
/// Another file can be used with (first one wins):
/// 1. the setting <c>ConfigFile</c> (command line <c>--ConfigFile path</c>; tests and visual checks use this),
/// 2. the environment variable PHOTOLIBRARY_CONFIG_FILE,
/// 3. in Development only: the dev server's own file (<c>developmentConfigFile</c>), so the dev server NEVER reads
///    the real machine file of a server installed on the same PC (task 4.1a).
/// </summary>
public static class ConfigFileLocator
{
    public const string OverrideVariable = "PHOTOLIBRARY_CONFIG_FILE";

    /// <summary>Name of the setting that points to another config file.</summary>
    public const string SettingName = "ConfigFile";

    /// <summary>Returns the config file path for the machine this code runs on.</summary>
    /// <param name="configFileSetting">The value of the <c>ConfigFile</c> setting, if any.</param>
    /// <param name="developmentConfigFile">The dev server's own config file. Pass it only in the Development environment.</param>
    public static string GetPath(string? configFileSetting = null, string? developmentConfigFile = null) =>
        !string.IsNullOrWhiteSpace(configFileSetting)
            ? configFileSetting
            : GetPath(
                OperatingSystem.IsWindows(),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetEnvironmentVariable(OverrideVariable),
                developmentConfigFile);

    /// <summary>Returns the config file path for the given inputs (testable version).</summary>
    public static string GetPath(bool isWindows, string commonAppDataFolder, string? overridePath, string? developmentConfigFile = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return overridePath;
        }

        if (!string.IsNullOrWhiteSpace(developmentConfigFile))
        {
            return developmentConfigFile;
        }

        return isWindows
            ? Path.Combine(commonAppDataFolder, "PhotoLibrary", "config.json")
            : "/etc/photolibrary/config.json";
    }

    /// <summary>
    /// The small start-up log of an installed Windows server: %ProgramData%\PhotoLibrary\logs, next to the config file.
    /// It is the one place the server can write when its library disk is missing (owner's decision Q3, 2026-12-18).
    /// Null on other systems (a Linux server logs to the console, which systemd or Docker keeps).
    /// </summary>
    public static string? GetStartupLogFolder(bool isWindows, string commonAppDataFolder) =>
        isWindows ? Path.Combine(commonAppDataFolder, "PhotoLibrary", "logs") : null;

    /// <summary>The start-up log folder for the machine this code runs on.</summary>
    public static string? GetStartupLogFolder() =>
        GetStartupLogFolder(OperatingSystem.IsWindows(), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
}
