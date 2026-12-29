namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.8b: the Debug-only media test page (scan, pending item, read without the original, media audit). The Release app must not have it:
/// no page, no route, no host class, no command. These tests read the source files; check 3.5 part C reads the compiled Release files
/// (that is the real proof).
/// </summary>
public sealed class DebugMediaTests
{
    private static readonly string[] DebugFiles = ["DebugMediaHost.cs", "DebugMediaPage.cs", "DebugMediaReceiver.cs"];
    private static readonly string[] Names = ["DebugMediaHost", "DebugMediaPage", "DebugMediaReceiver", "media-test", "pending-create", "delete-owned"];

    [Theory]
    [InlineData("DebugMediaHost.cs")]
    [InlineData("DebugMediaPage.cs")]
    [InlineData("DebugMediaReceiver.cs")]
    public void TheDebugMediaFile_IsOneWholeFileInsideDebugOnly(string file)
    {
        var lines = MobileProjectFiles.Read("DebugMedia", file).Replace("\r", "").Split('\n')
            .Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();

        Assert.Equal("#if DEBUG", lines[0]);
        Assert.Equal("#endif", lines[^1]);
        Assert.Single(lines, l => l.StartsWith("#if", StringComparison.Ordinal)); // nothing in the middle can switch it back on
        Assert.Single(lines, l => l.StartsWith("#endif", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("#else", StringComparison.Ordinal) || l.StartsWith("#elif", StringComparison.Ordinal));
    }

    [Fact]
    public void TheDebugMediaFolder_HoldsOnlyTheThreeDebugFiles()
    {
        // A third file added later would have to be checked too: this test makes that a conscious step.
        var files = Directory.EnumerateFiles(MobileProjectFiles.PathTo("DebugMedia")).Select(Path.GetFileName).Order().ToList();

        Assert.Equal(DebugFiles.Order(), files);
    }

    [Fact]
    public void NoOtherFileOfTheApp_NamesTheDebugMediaPage_OutsideADebugBlock()
    {
        var offenders = new List<string>();
        foreach (var file in AppSourceFiles().Where(f => !f.Contains($"{Path.DirectorySeparatorChar}DebugMedia{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var outsideDebug = DebugBlocks.WithoutDebugCode(File.ReadAllText(file));
            if (Names.Any(name => outsideDebug.Contains(name, StringComparison.Ordinal)))
            {
                offenders.Add(Path.GetRelativePath(MobileProjectFiles.Folder, file));
            }
        }

        Assert.True(offenders.Count == 0, "These files name the Debug media page outside #if DEBUG: " + string.Join(", ", offenders));
    }

    [Fact]
    public void TheDebugMediaHost_IsRegisteredOnlyInsideDebugInMauiProgram()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("new DebugMedia.DebugMediaHost(", program); // it IS registered in Debug...
        Assert.DoesNotContain("DebugMedia", DebugBlocks.WithoutDebugCode(program)); // ...and only there
    }

    [Fact]
    public void ThePage_HasTheRouteMediaTest_AndNoPageLinksToIt()
    {
        Assert.Contains("[Route(DebugMediaPage.RouteText)]", MobileProjectFiles.Read("DebugMedia", "DebugMediaPage.cs"));
        Assert.Contains("\"/media-test\"", MobileProjectFiles.Read("DebugMedia", "DebugMediaPage.cs"));

        var linking = AppSourceFiles()
            .Where(f => Path.GetExtension(f) is ".razor" or ".html")
            .Where(f => File.ReadAllText(f).Contains("media-test", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(linking); // not in the bottom bar, not in any other page: only the check opens it
    }

    [Fact]
    public void TheDebugCommands_ThatMakeOrDeleteItems_AreOnlyInTheDebugHost()
    {
        // The real photo list class must be read-only: it has no way to create, change or delete an item.
        var realMedia = MobileProjectFiles.Read("Platforms", "Android", "Media", "MediaStorePhoneMedia.cs");

        Assert.DoesNotContain(".Insert(", realMedia);
        Assert.DoesNotContain(".Update(", realMedia);
        Assert.DoesNotContain(".Delete(", realMedia);
        Assert.DoesNotContain("OpenOutputStream", realMedia);
    }

    [Fact]
    public void FoldersCommand_GivesCountsAndNoFileNames()
    {
        // Task 5.2a: the owner runs it on a phone with their own photos, so the answer must never hold a file name.
        var host = MobileProjectFiles.Read("DebugMedia", "DebugMediaHost.cs");
        var start = host.IndexOf("private string CountFolders()", StringComparison.Ordinal);
        var end = host.IndexOf("// ---------------------------------------------------------------- the list", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "CountFolders was not found where this test looks for it.");
        var command = host[start..end];

        Assert.Contains("case \"folders\"", host);
        Assert.Contains("\"relative_path\"", command);
        Assert.Contains("\"bucket_display_name\"", command);
        Assert.Contains("\"owner_package_name\"", command);
        Assert.Contains("images={c.Value.Images} videos={c.Value.Videos}", command);
        foreach (var fileNameSource in new[] { "_display_name\"", "\"_data\"", "\"title\"", "FileName", "ListAllAsync" })
        {
            // "bucket_display_name" is the folder's name: it is removed before looking for the file's "_display_name".
            Assert.DoesNotContain(fileNameSource, command.Replace("\"bucket_display_name\"", "", StringComparison.Ordinal), StringComparison.Ordinal);
        }
    }

    private static IEnumerable<string> AppSourceFiles() =>
        Directory.EnumerateFiles(MobileProjectFiles.Folder, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Path.GetExtension(f) is ".cs" or ".razor" or ".xml" or ".xaml" or ".csproj" or ".json" or ".html" or ".css" or ".js" or ".props" or ".targets" or ".txt");
}
