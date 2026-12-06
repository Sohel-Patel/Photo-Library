using System.Runtime.CompilerServices;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Tests;

/// <summary>
/// Second safety net (the first is the ConfigFile setting in <see cref="TestServerFactory"/>): before any test runs,
/// point PHOTOLIBRARY_CONFIG_FILE to a temp file that never exists. So even a test server made some other way
/// never reads or writes the real %ProgramData%\PhotoLibrary\config.json of this computer.
/// </summary>
internal static class RealConfigFileGuard
{
    public static readonly string NeverUsedConfigFile =
        Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", "no-config-file-here", "config.json");

#pragma warning disable CA2255 // a module initializer is exactly what we want here: it runs before every test
    [ModuleInitializer]
    internal static void PointConfigFileAway() =>
        Environment.SetEnvironmentVariable(ConfigFileLocator.OverrideVariable, NeverUsedConfigFile);
#pragma warning restore CA2255

    /// <summary>The path the server would use on this computer without any override.</summary>
    public static string RealConfigFile =>
        ConfigFileLocator.GetPath(
            OperatingSystem.IsWindows(),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            overridePath: null);
}
