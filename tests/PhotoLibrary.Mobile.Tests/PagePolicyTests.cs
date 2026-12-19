using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 4.3b: the Content-Security-Policy in the phone app's page (<c>wwwroot/index.html</c>, a meta tag). The page is served by the
/// app itself, so the server's header never reaches it. These tests read the page as text.
/// </summary>
public class PagePolicyTests
{
    private static string Page() => MobileProjectFiles.Read("wwwroot", "index.html");

    internal static string Policy()
    {
        var match = Regex.Match(Page(), @"<meta\s+http-equiv=""Content-Security-Policy""\s+content=""([^""]*)""", RegexOptions.IgnoreCase);
        Assert.True(match.Success, "index.html has no Content-Security-Policy meta tag");
        return match.Groups[1].Value;
    }

    internal static string Directive(string policy, string name) =>
        policy.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part.StartsWith(name + " ", StringComparison.Ordinal))
            .Select(part => part[(name.Length + 1)..])
            .Single();

    [Fact]
    public void ThePage_HasExactlyOnePolicyMetaTag()
    {
        Assert.Single(Regex.Matches(Page(), @"http-equiv=""Content-Security-Policy""", RegexOptions.IgnoreCase));
    }

    [Fact]
    public void ThePolicy_IsBeforeEveryLinkAndScript()
    {
        var page = Page();
        var policyAt = page.IndexOf("http-equiv=\"Content-Security-Policy\"", StringComparison.OrdinalIgnoreCase);

        Assert.True(policyAt > 0);
        Assert.True(policyAt < page.IndexOf("<link", StringComparison.Ordinal), "a link comes before the policy");
        Assert.True(policyAt < page.IndexOf("<script", StringComparison.Ordinal), "a script comes before the policy");
    }

    [Fact]
    public void Scripts_AreOnlyFromThePageItself_NeverEvalOrInline()
    {
        var policy = Policy();

        Assert.Equal("'self'", Directive(policy, "script-src"));
        Assert.DoesNotContain("'unsafe-eval'", policy);
        Assert.DoesNotContain("'wasm-unsafe-eval'", policy); // the app has no WebAssembly
        Assert.DoesNotContain("*", policy);
        Assert.DoesNotContain("http:", policy);
        Assert.DoesNotContain("https:", policy);
    }

    [Fact]
    public void OnlyStyles_MayBeInline()
    {
        var policy = Policy();

        Assert.Equal("'self' 'unsafe-inline'", Directive(policy, "style-src"));
        Assert.DoesNotContain("'unsafe-inline'", Directive(policy, "script-src"));
        Assert.DoesNotContain("'unsafe-inline'", Directive(policy, "default-src"));
    }

    [Fact]
    public void Photos_Videos_AndTheApi_AllComeFromThePagesOwnAddress()
    {
        var policy = Policy();

        Assert.Equal("'self'", Directive(policy, "default-src"));
        Assert.Equal("'self' data: blob:", Directive(policy, "img-src"));  // thumbnails through the app, zoomed pictures (blob:), the empty icon (data:)
        Assert.Equal("'self' blob:", Directive(policy, "media-src"));      // video through the app
        Assert.Equal("'self'", Directive(policy, "connect-src"));
        Assert.Equal("'self'", Directive(policy, "font-src"));
    }

    [Fact]
    public void PluginsBaseAddressAndForms_AreClosed()
    {
        var policy = Policy();

        Assert.Equal("'none'", Directive(policy, "object-src"));
        Assert.Equal("'self'", Directive(policy, "base-uri"));
        Assert.Equal("'self'", Directive(policy, "form-action"));
    }

    [Fact]
    public void FrameAncestors_IsNotInTheMetaTag_BecauseABrowserIgnoresItThereAndLogsAnError()
    {
        Assert.DoesNotContain("frame-ancestors", Policy());
    }

    [Fact]
    public void ThePage_HasNoInlineScriptAndNoInlineEventHandler()
    {
        var page = Page();
        var withoutComments = Regex.Replace(page, "<!--.*?-->", "", RegexOptions.Singleline);

        foreach (Match script in Regex.Matches(withoutComments, @"<script\b[^>]*>", RegexOptions.IgnoreCase))
        {
            Assert.Contains(" src=\"", script.Value); // every script is a file
        }

        Assert.Empty(Regex.Matches(withoutComments, @"<script[^>]*>\s*[^<\s]", RegexOptions.IgnoreCase)); // nothing written between <script> and </script>
        Assert.DoesNotMatch(@"\son[a-z]+\s*=", withoutComments);          // onclick=, onload=, onerror= ...
        Assert.DoesNotMatch(@"(?i)javascript:", withoutComments);
    }

    [Fact]
    public void NoScreenOfTheApp_OrTheSharedLibrary_WritesAnInlineHandlerOrAScript()
    {
        var root = Path.GetFullPath(Path.Combine(MobileProjectFiles.Folder, ".."));
        var files = new[] { Path.Combine(root, "PhotoLibrary.Mobile"), Path.Combine(root, "PhotoLibrary.UI") }
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.razor", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();
        Assert.NotEmpty(files);

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.False(Regex.IsMatch(text, @"<script\b", RegexOptions.IgnoreCase), $"{Path.GetFileName(file)} has a <script>");
            // "@onclick" is Blazor's own handler (a listener, not an inline attribute). A plain onclick="..." is an inline handler.
            Assert.False(Regex.IsMatch(text, @"(?<![@\w:-])on[a-z]+\s*=\s*"""), $"{Path.GetFileName(file)} has an inline event handler"); // lower case only: OnRetry="..." is a Blazor component parameter
            Assert.False(Regex.IsMatch(text, @"(?i)javascript:"), $"{Path.GetFileName(file)} has a javascript: link");
        }
    }

    [Fact]
    public void TheSharedScripts_NeverUseEvalOrBuildCodeFromText()
    {
        var folder = Path.GetFullPath(Path.Combine(MobileProjectFiles.Folder, "..", "PhotoLibrary.UI", "wwwroot", "js"));
        var scripts = Directory.GetFiles(folder, "*.js");
        Assert.NotEmpty(scripts);

        foreach (var script in scripts)
        {
            var text = Regex.Replace(File.ReadAllText(script), @"//[^\n]*|/\*.*?\*/", "", RegexOptions.Singleline);
            Assert.DoesNotMatch(@"(?<![\w.])eval\s*\(", text);
            Assert.DoesNotMatch(@"new\s+Function\s*\(", text);
            Assert.DoesNotMatch(@"set(Timeout|Interval)\s*\(\s*[""'`]", text); // a string given to setTimeout is eval
        }
    }
}
