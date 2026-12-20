using System.Text.Json;
using System.Text.RegularExpressions;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.WindowsService;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>
/// The README for the people who install PhotoLibrary (task 4.4a), read as text. Its numbers, file names and paths must be
/// the real ones: when the code changes and the README does not, one of these tests fails.
/// </summary>
public sealed class ReadmeTests
{
    private static string Readme() => RepoFiles.Read("README.md");

    private static JsonElement AppSettings() =>
        JsonDocument.Parse(RepoFiles.Read("src", "PhotoLibrary.Server", "appsettings.json")).RootElement;

    [Fact]
    public void Readme_NamesTheInstallerFile_LikeTheInstallerScriptMakesIt()
    {
        // The installer script names its file "PhotoLibrary-Setup-{#AppVersion}.exe".
        Assert.Contains("OutputBaseFilename=PhotoLibrary-Setup-{#AppVersion}", RepoFiles.Read("deploy", "windows", "PhotoLibrary.iss"));
        Assert.Contains("PhotoLibrary-Setup-<version>.exe", Readme());
    }

    [Fact]
    public void Readme_UsesThePortFromTheServerSettings()
    {
        var port = AppSettings().GetProperty("Port").GetInt32();

        Assert.Equal(5080, port);
        Assert.Contains($"http://localhost:{port}", Readme());
        Assert.Contains($"\"Port\"", Readme());
    }

    [Fact]
    public void Readme_UsesTheConfigFilePathTheCodeReallyUses()
    {
        var path = ConfigFileLocator.GetPath(isWindows: true, @"C:\ProgramData", overridePath: null);

        Assert.Equal(@"C:\ProgramData\PhotoLibrary\config.json", path);
        Assert.Contains(path, Readme());
    }

    [Fact]
    public void Readme_UsesTheStartupLogFolderTheCodeReallyUses()
    {
        var folder = ConfigFileLocator.GetStartupLogFolder(isWindows: true, @"C:\ProgramData");

        Assert.Contains(folder!, Readme());
    }

    [Fact]
    public void Readme_NamesTheServiceAndTheProgramFolder_LikeTheInstaller()
    {
        var iss = RepoFiles.Read("deploy", "windows", "PhotoLibrary.iss");
        var readme = Readme();

        Assert.Contains($"#define ServiceName \"{WindowsServiceSetup.ServiceName}\"", iss);
        Assert.Contains($"**{WindowsServiceSetup.ServiceName}**", readme);
        Assert.Contains("#define AppName \"PhotoLibrary\"", iss);
        Assert.Contains(@"DefaultDirName={autopf}\{#AppName}", iss);
        Assert.Contains(@"C:\Program Files\PhotoLibrary", readme);
        Assert.Contains("UninstallDisplayName={#AppName} server", iss);
        Assert.Contains("**PhotoLibrary server**", readme);
    }

    [Fact]
    public void Readme_UploadLimitAndTrashDays_AreTheRealSettings()
    {
        var settings = AppSettings();
        var readme = Readme();

        Assert.Equal(4096, settings.GetProperty("MaxUploadSizeMb").GetInt32());
        Assert.Contains("4 GB", readme);
        Assert.Contains("4,096 MB", readme);
        Assert.Equal(30, settings.GetProperty("TrashDays").GetInt32());
        Assert.Contains("30 days", readme);
        Assert.Equal(30, settings.GetProperty("LibraryRecheckSeconds").GetInt32());
        Assert.Contains("every 30 seconds", readme);
        Assert.Equal(8, settings.GetProperty("Auth").GetProperty("MinPasswordLength").GetInt32());
        Assert.Contains("at least 8 characters", readme);
    }

    [Fact]
    public void Readme_LibraryNotFoundHeading_IsTheOneTheServerShows()
    {
        var folder = new LibraryFolderFacts(Exists: false, IsEmpty: true, HasDatabase: false, MarkerReadResult.Missing);
        var decision = LibraryIdentityRules.Decide(@"D:\PhotoLibrary", folder, "00000000000000000000000000000001");
        var text = LibraryProblemTexts.Describe(decision, folder, @"D:\PhotoLibrary", 30);

        Assert.Contains($"**{text.Headline}**", Readme());
        Assert.Contains(StorageLayout.MarkerFileName, Readme());
    }

    [Fact]
    public void Readme_NeedsNoDeveloperTool_AndLinksTheDeveloperGuide()
    {
        var readme = Readme();

        Assert.DoesNotMatch(new Regex(@"\bdotnet\b|\bgit\b|\bnpm\b|ExecutionPolicy|\bsc (stop|start)\b|\bwinget\b"), readme);
        Assert.Contains("(docs/developer-guide.md)", readme);
        Assert.True(File.Exists(Path.Combine(RepoFiles.Root(), "docs", "developer-guide.md")));
    }

    [Fact]
    public void Readme_SaysTheInstallerIsNotSigned_AndWhatToClick()
    {
        var readme = Readme();

        Assert.Contains("Windows protected your PC", readme);
        Assert.Contains("**More info**", readme);
        Assert.Contains("**Run anyway**", readme);
    }

    [Fact]
    public void Readme_ExplainsSmartAppControl_HowToCheckItHowToTurnItOffAndTheWarning()
    {
        var readme = Readme();

        Assert.Contains("Smart App Control", readme);
        Assert.Contains("**App & browser control**", readme);
        Assert.Contains("no \"Run anyway\"", readme);
        Assert.Contains("cannot turn Smart App Control on again", readme);
        Assert.Contains("Windows Defender", readme);
    }
}
