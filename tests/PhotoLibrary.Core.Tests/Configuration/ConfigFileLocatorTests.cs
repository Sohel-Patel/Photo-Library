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

    [Fact]
    public void ConfigFileSetting_WinsOverEverything()
    {
        // Tests and visual checks give "--ConfigFile <temp path>", so they never use the real machine file.
        var path = ConfigFileLocator.GetPath(configFileSetting: "/tmp/check/config.json");

        Assert.Equal("/tmp/check/config.json", path);
    }
}
