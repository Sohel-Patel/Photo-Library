namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.7d: the Debug-only engine page. The Release app must not have it: no page, no route, no host class, and not even the backup
/// project. These tests read the source files; check 3.5 part C reads the compiled Release files (that is the real proof).
/// </summary>
public sealed class DebugEngineTests
{
    private static readonly string[] DebugFiles = ["DebugEngineHost.cs", "DebugEnginePage.cs"];
    private static readonly string[] Names = ["DebugEngineHost", "DebugEnginePage", "engine-test"];

    [Theory]
    [InlineData("DebugEngineHost.cs")]
    [InlineData("DebugEnginePage.cs")]
    public void TheDebugEngineFile_IsOneWholeFileInsideDebugOnly(string file)
    {
        var lines = MobileProjectFiles.Read("DebugEngine", file).Replace("\r", "").Split('\n')
            .Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();

        Assert.Equal("#if DEBUG", lines[0]);
        Assert.Equal("#endif", lines[^1]);
        Assert.Single(lines, l => l.StartsWith("#if", StringComparison.Ordinal)); // nothing in the middle can switch it back on
        Assert.Single(lines, l => l.StartsWith("#endif", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("#else", StringComparison.Ordinal) || l.StartsWith("#elif", StringComparison.Ordinal));
    }

    [Fact]
    public void TheDebugEngineFolder_HoldsOnlyTheTwoDebugFiles()
    {
        // A third file added later would have to be checked too: this test makes that a conscious step.
        var files = Directory.EnumerateFiles(MobileProjectFiles.PathTo("DebugEngine")).Select(Path.GetFileName).Order().ToList();

        Assert.Equal(DebugFiles.Order(), files);
    }

    [Fact]
    public void NoOtherFileOfTheApp_NamesTheDebugEnginePage_OutsideADebugBlock()
    {
        var offenders = new List<string>();
        foreach (var file in AppSourceFiles().Where(f => !f.Contains($"{Path.DirectorySeparatorChar}DebugEngine{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var outsideDebug = DebugBlocks.WithoutDebugCode(File.ReadAllText(file));
            if (Names.Any(name => outsideDebug.Contains(name, StringComparison.Ordinal)))
            {
                offenders.Add(Path.GetRelativePath(MobileProjectFiles.Folder, file));
            }
        }

        Assert.True(offenders.Count == 0, "These files name the Debug engine page outside #if DEBUG: " + string.Join(", ", offenders));
    }

    [Fact]
    public void TheDebugEngineHost_IsRegisteredOnlyInsideDebugInMauiProgram()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("new DebugEngine.DebugEngineHost(", program); // it IS registered in Debug...
        Assert.DoesNotContain("DebugEngine", DebugBlocks.WithoutDebugCode(program)); // ...and only there
    }

    [Fact]
    public void ThePage_HasTheRouteEngineTest_AndNoPageLinksToIt()
    {
        Assert.Contains("[Route(DebugEnginePage.RouteText)]", MobileProjectFiles.Read("DebugEngine", "DebugEnginePage.cs"));
        Assert.Contains("\"/engine-test\"", MobileProjectFiles.Read("DebugEngine", "DebugEnginePage.cs"));

        var linking = AppSourceFiles()
            .Where(f => Path.GetExtension(f) is ".razor" or ".html")
            .Where(f => File.ReadAllText(f).Contains("engine-test", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(linking); // not in the bottom bar, not in any other page: only the check opens it
    }

    [Fact]
    public void TheBackupProject_IsReferencedInEveryBuild_SinceTheRealBackupScreensUseIt()
    {
        // Task 3.8b: before this the Backup project was Debug only (only the engine page used it). Now the real app needs it (the photo
        // list, the permissions, later the Backup tab), so the reference has no condition. The Debug-only PAGES stay Debug-only.
        var project = MobileProjectFiles.Project();

        var references = project.Descendants("ProjectReference")
            .Where(r => (r.Attribute("Include")?.Value ?? "").Contains("PhotoLibrary.Backup", StringComparison.Ordinal))
            .ToList();

        var reference = Assert.Single(references);
        var group = reference.Parent!;
        Assert.Equal("ItemGroup", group.Name.LocalName);
        Assert.Null(group.Attribute("Condition"));
        Assert.Null(reference.Attribute("Condition"));
    }

    [Fact]
    public void TheEnginePage_UsesTheAppsGuardedHttpChain_NotItsOwnClient()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("NewPageClient(services)", program[program.IndexOf("DebugEngineHost", StringComparison.Ordinal)..]);
        Assert.DoesNotContain("new HttpClient", MobileProjectFiles.Read("DebugEngine", "DebugEngineHost.cs"));
    }

    private static IEnumerable<string> AppSourceFiles() =>
        Directory.EnumerateFiles(MobileProjectFiles.Folder, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Path.GetExtension(f) is ".cs" or ".razor" or ".xml" or ".xaml" or ".csproj" or ".json" or ".html" or ".css" or ".js" or ".props" or ".targets" or ".txt");
}
