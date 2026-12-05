namespace PhotoLibrary.Core.Configuration;

/// <summary>
/// Finds the machine-wide config file written by the installer or the admin.
/// Windows: %ProgramData%\PhotoLibrary\config.json. Linux and others: /etc/photolibrary/config.json.
/// The environment variable PHOTOLIBRARY_CONFIG_FILE can point to another file.
/// </summary>
public static class ConfigFileLocator
{
    public const string OverrideVariable = "PHOTOLIBRARY_CONFIG_FILE";

    /// <summary>Returns the config file path for the machine this code runs on.</summary>
    public static string GetPath() =>
        GetPath(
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
