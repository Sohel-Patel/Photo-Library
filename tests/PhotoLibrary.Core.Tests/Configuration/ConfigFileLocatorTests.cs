using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Core.Tests.Configuration;

public class ConfigFileLocatorTests
{
    [Fact]
    public void Windows_uses_ProgramData()
    {
        var path = ConfigFileLocator.GetPath(isWindows: true, commonAppDataFolder: "C:\\ProgramData", overridePath: null);

        Assert.Equal(Path.Combine("C:\\ProgramData", "PhotoLibrary", "config.json"), path);
    }

    [Fact]
    public void Linux_uses_etc()
    {
        var path = ConfigFileLocator.GetPath(isWindows: false, commonAppDataFolder: "/usr/share", overridePath: null);

        Assert.Equal("/etc/photolibrary/config.json", path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Override_variable_wins_on_every_OS(bool isWindows)
    {
        var path = ConfigFileLocator.GetPath(isWindows, "C:\\ProgramData", overridePath: "/custom/config.json");

        Assert.Equal("/custom/config.json", path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Empty_override_is_ignored(string overridePath)
    {
        var path = ConfigFileLocator.GetPath(isWindows: false, "/usr/share", overridePath);

        Assert.Equal("/etc/photolibrary/config.json", path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DevelopmentFile_IsUsed_InsteadOfTheMachineFile(bool isWindows)
    {
        var path = ConfigFileLocator.GetPath(isWindows, "C:\\ProgramData", overridePath: null, developmentConfigFile: "C:\\repo\\config.development.json");

        Assert.Equal("C:\\repo\\config.development.json", path);
    }

    [Fact]
    public void EnvironmentVariable_BeatsTheDevelopmentFile()
    {
        var path = ConfigFileLocator.GetPath(true, "C:\\ProgramData", overridePath: "D:\\mine\\config.json", developmentConfigFile: "C:\\repo\\config.development.json");

        Assert.Equal("D:\\mine\\config.json", path);
    }

    [Fact]
    public void ConfigFileSetting_BeatsTheDevelopmentFile()
    {
        var path = ConfigFileLocator.GetPath(configFileSetting: "/tmp/check/config.json", developmentConfigFile: "/repo/config.development.json");

        Assert.Equal("/tmp/check/config.json", path);
    }

    [Fact]
    public void StartupLogFolder_OnWindows_IsNextToTheConfigFile()
    {
        var folder = ConfigFileLocator.GetStartupLogFolder(isWindows: true, commonAppDataFolder: "C:\\ProgramData");

        Assert.Equal(Path.Combine("C:\\ProgramData", "PhotoLibrary", "logs"), folder);
        Assert.Equal(
            Path.GetDirectoryName(ConfigFileLocator.GetPath(true, "C:\\ProgramData", null)),
            Path.GetDirectoryName(folder));
    }

    [Fact]
    public void StartupLogFolder_OnLinux_IsNone_TheConsoleLogIsKeptBySystemd()
    {
        Assert.Null(ConfigFileLocator.GetStartupLogFolder(isWindows: false, commonAppDataFolder: "/usr/share"));
    }

    [Fact]
    public void ConfigFileSetting_WinsOverEverything()
    {
        // Tests and visual checks give "--ConfigFile <temp path>", so they never use the real machine file.
        var path = ConfigFileLocator.GetPath(configFileSetting: "/tmp/check/config.json");

        Assert.Equal("/tmp/check/config.json", path);
    }
}
