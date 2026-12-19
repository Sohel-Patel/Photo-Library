using System.Text.RegularExpressions;

namespace PhotoLibrary.UI.Tests.Styles;

/// <summary>
/// Task 4.3a: the server's Content-Security-Policy allows scripts from the server's own files only. An inline event handler
/// (<c>onclick="..."</c>) or an inline <c>&lt;script&gt;</c> in the web app's markup would be blocked by the browser,
/// so the app would break. This reads the markup as text and keeps them out.
/// </summary>
public sealed class NoInlineScriptTests
{
    private static readonly Regex InlineHandler = new(@"\son[a-z]+\s*=\s*"""); // lower case only: a component parameter such as OnOpenApp="..." is not an HTML attribute
    private static readonly Regex InlineScript = new(@"<script(?![^>]*\ssrc=)", RegexOptions.IgnoreCase);

    public static TheoryData<string> MarkupFiles()
    {
        var data = new TheoryData<string>();
        foreach (var folder in new[] { "PhotoLibrary.UI", "PhotoLibrary.Web" })
        {
            var root = Path.GetDirectoryName(RepoFiles.PathOf("src", folder, "x"))!;
            foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".razor") || f.EndsWith(".html") || f.EndsWith(".cshtml"))
                         .Where(f => !IsBuildOutput(f)))
            {
                data.Add(Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/') + "|" + folder);
            }
        }

        return data;
    }

    private static bool IsBuildOutput(string file)
    {
        var parts = file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Contains("bin") || parts.Contains("obj");
    }

    [Theory]
    [MemberData(nameof(MarkupFiles))]
    public void WebAppMarkup_HasNoInlineEventHandlerAndNoInlineScript(string fileAndProject)
    {
        var (file, project) = (fileAndProject.Split('|')[0], fileAndProject.Split('|')[1]);
        var text = RepoFiles.Read("src", project, file);

        Assert.DoesNotMatch(InlineHandler, text);
        Assert.DoesNotMatch(InlineScript, text);
    }

    [Fact]
    public void TheViewer_MarksALoadedPreviewInItsScript_NotInTheMarkup()
    {
        Assert.DoesNotContain("onload=", RepoFiles.Read("src", "PhotoLibrary.UI", "Components", "Viewer", "PhotoViewer.razor"));
        Assert.Contains("'load', onPreviewLoad, true", RepoFiles.Read("src", "PhotoLibrary.UI", "wwwroot", "js", "viewer.js"));
    }
}
