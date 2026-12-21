using System.Text.RegularExpressions;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>The Windows publish script and the version number, read as text (task 4.1b).</summary>
public sealed class PublishScriptTests
{
    private static string Root() => RepoFiles.Root();

    private static string Script() => RepoFiles.Read("deploy", "windows", "publish.ps1");

    [Fact]
    public void PublishScript_BuildsWindows64Release()
    {
        var script = Script();
        Assert.Contains("-r win-x64", script);
        Assert.Contains("-c Release", script);
    }

    [Fact]
    public void PublishScript_IsSelfContained_SoNoDotNetIsNeededOnTheFamilyPc()
    {
        Assert.Contains("--self-contained true", Script());
    }

    [Fact]
    public void PublishScript_DoesNotTrim_BecauseBlazorAndEfCoreBreakWhenTrimmed()
    {
        var script = Script();
        Assert.Contains("PublishTrimmed=false", script);
        Assert.DoesNotContain("PublishTrimmed=true", script);
    }

    // Release 0.2.0: the web app inside the published server WAS trimmed, and every admin page crashed. These guard the fix.

    [Fact]
    public void WebApp_IsNeverTrimmed()
    {
        var project = RepoFiles.Read("src", "PhotoLibrary.Web", "PhotoLibrary.Web.csproj");
        Assert.Contains("<PublishTrimmed>false</PublishTrimmed>", project);
        Assert.DoesNotContain("<PublishTrimmed>true", project);
        Assert.DoesNotContain("<TrimMode>", project);
    }

    [Fact]
    public void PublishScript_DeletesTheWebAppsOldReleaseFolders_BeforePublishing_SoOldTrimmedFilesAreNeverShipped()
    {
        var script = Script();
        var deleteFolders = script.IndexOf("foreach ($folder in 'obj\\Release', 'bin\\Release')", StringComparison.Ordinal);
        var publish = script.IndexOf("dotnet publish (Join-Path", StringComparison.Ordinal);
        Assert.True(deleteFolders > 0, "the web app's obj\\Release and bin\\Release are not deleted");
        Assert.True(deleteFolders < publish, "the old folders must be deleted BEFORE dotnet publish");
        Assert.Contains(@"src\PhotoLibrary.Web", script);
    }

    [Fact]
    public void PublishScript_StopsWhenThePublishedWebAppIsTrimmed()
    {
        var script = Script();
        var publish = script.IndexOf("dotnet publish (Join-Path", StringComparison.Ordinal);
        var check = script.IndexOf("The web app is TRIMMED", StringComparison.Ordinal);
        Assert.True(check > publish, "the trimming check must run AFTER dotnet publish");
        Assert.Contains(@"wwwroot\_framework", script); // the published files ...
        Assert.Contains(@"obj\Release\net10.0\webcil", script); // ... compared with the untrimmed files of the build
        Assert.Contains("-ne $file.Length", script);
    }

    [Fact]
    public void PublishScript_WritesToArtifactsWindowsServer_AndStartsFromAnEmptyFolder()
    {
        var script = Script();
        Assert.Contains(@"artifacts\windows\server", script);
        Assert.Contains("Remove-Item $Output -Recurse -Force", script);
    }

    [Fact]
    public void Version_IsSetInOnePlace_DirectoryBuildProps()
    {
        var props = File.ReadAllText(Path.Combine(Root(), "Directory.Build.props"));
        Assert.Matches(new Regex(@"<Version>\d+\.\d+\.\d+</Version>"), props);

        foreach (var project in Directory.GetFiles(Path.Combine(Root(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("<Version>", File.ReadAllText(project));
        }
    }

    [Fact]
    public void ServerVersion_ComesFromThatNumber()
    {
        var props = File.ReadAllText(Path.Combine(Root(), "Directory.Build.props"));
        var expected = Regex.Match(props, @"<Version>(\d+\.\d+\.\d+)</Version>").Groups[1].Value;
        Assert.Equal(expected, AppVersion.Short);
    }
}
