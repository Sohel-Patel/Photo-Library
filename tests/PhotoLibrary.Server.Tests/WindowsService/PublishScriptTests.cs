using System.Text.RegularExpressions;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>The Windows publish script and the version number, read as text (task 4.1b).</summary>
public sealed class PublishScriptTests
{
    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PhotoLibrary.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("PhotoLibrary.slnx not found");
    }

    private static string Script() => File.ReadAllText(Path.Combine(Root(), "deploy", "windows", "publish.ps1"));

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
