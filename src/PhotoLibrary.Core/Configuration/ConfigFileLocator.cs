namespace PhotoLibrary.Core.Configuration;

/// <summary>
/// Finds the machine-wide config file written by the installer, the admin or the setup wizard.
/// Windows: %ProgramData%\PhotoLibrary\config.json. Linux and others: /etc/photolibrary/config.json.
/// Another file can be used with (first one wins):
/// 1. the setting <c>ConfigFile</c> (command line <c>--ConfigFile path</c>; tests and visual checks use this),
/// 2. the environment variable PHOTOLIBRARY_CONFIG_FILE.
/// </summary>
public static class ConfigFileLocator
{
    public const string OverrideVariable = "PHOTOLIBRARY_CONFIG_FILE";

    /// <summary>Name of the setting that points to another config file.</summary>
    public const string SettingName = "ConfigFile";

    /// <summary>Returns the config file path for the machine this code runs on.</summary>
    /// <param name="configFileSetting">The value of the <c>ConfigFile</c> setting, if any.</param>
    public static string GetPath(string? configFileSetting = null) =>
        !string.IsNullOrWhiteSpace(configFileSetting)
            ? configFileSetting
            : GetPath(
                OperatingSystem.IsWindows(),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetEnvironmentVariable(OverrideVariable));

    /// <summary>Returns the config file path for the given inputs (testable version).</summary>
    public static string GetPath(bool isWindows, string commonAppDataFolder, string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return overridePath;
        }

        return isWindows
            ? Path.Combine(commonAppDataFolder, "PhotoLibrary", "config.json")
            : "/etc/photolibrary/config.json";
    }
}
