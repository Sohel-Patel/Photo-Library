using System.Globalization;
using System.Text.RegularExpressions;
using PhotoLibrary.UI.Timeline;

namespace PhotoLibrary.UI.Tests.Styles;

/// <summary>
/// The style sheet of the grid, the viewer, the question dialog and the Trash page lives once, in PhotoLibrary.UI,
/// and both apps (web and phone) link it. These tests read the files as plain text.
/// </summary>
public sealed partial class SharedStylesTests
{
    private const string SharedLink = "_content/PhotoLibrary.UI/css/photolibrary.css";

    private static string Shared => RepoFiles.Read("src", "PhotoLibrary.UI", "wwwroot", "css", "photolibrary.css");

    private static string WebCss => RepoFiles.Read("src", "PhotoLibrary.Web", "wwwroot", "css", "app.css");

    private static string MobileCss => RepoFiles.Read("src", "PhotoLibrary.Mobile", "wwwroot", "app.css");

    [Theory]
    [InlineData("PhotoLibrary.Web", "css/app.css")]
    [InlineData("PhotoLibrary.Mobile", "app.css")]
    public void SharedStyles_AreLinkedByTheWebAppAndTheApp(string project, string ownCss)
    {
        var html = RepoFiles.Read("src", project, "wwwroot", "index.html");

        var shared = html.IndexOf($"href=\"{SharedLink}\"", StringComparison.Ordinal);
        var own = html.IndexOf($"href=\"{ownCss}\"", StringComparison.Ordinal);

        Assert.True(shared >= 0, $"{project} does not link {SharedLink}");
        Assert.True(own >= 0, $"{project} does not link {ownCss}");
        Assert.True(shared < own, "the shared file must come first: the app's own file may then change a detail");
    }

    [Theory]
    [InlineData(".timeline-grid")]
    [InlineData(".month-cells")]
    [InlineData(".cell")]
    [InlineData(".play-badge")]
    [InlineData(".viewer")]
    [InlineData(".viewer-button")]
    [InlineData(".viewer-stage")]
    [InlineData(".confirm-dialog")]
    [InlineData(".confirm-buttons")]
    [InlineData(".button-danger")]
    [InlineData(".button-danger-outline")]
    [InlineData(".trash-grid")]
    [InlineData(".trash-actions")]
    public void GridViewerTrashStyles_AreOnlyInTheSharedFile(string selector)
    {
        Assert.True(DefinesRule(Shared, selector), $"{selector} is not in the shared file");
        Assert.False(DefinesRule(WebCss, selector), $"{selector} is still in the web app's own file");
        Assert.False(DefinesRule(MobileCss, selector), $"{selector} is still in the phone app's own file");
    }

    [Fact]
    public void Colours_AreOnlyInTheSharedFile()
    {
        Assert.Contains("--primary:", Shared, StringComparison.Ordinal);
        Assert.DoesNotContain("--primary:", WebCss, StringComparison.Ordinal);
        Assert.DoesNotContain("--primary:", MobileCss, StringComparison.Ordinal);
    }

    [Fact]
    public void GridGapAndMonthHeaderInCss_MatchGridLayout()
    {
        // GridLayout works out the height of a month from these numbers. If the style sheet says something else,
        // months get the wrong height and the page jumps while photos load.
        var gap = Property(Shared, ".month-cells", "gap");
        var headerHeight = Property(Shared, ".month-header", "height");

        Assert.Equal(GridLayout.Gap, Pixels(gap));
        Assert.Equal(40, Pixels(headerHeight)); // the header is measured in the browser; 40 px is the number in the CSS comment
    }

    // ----- Reading the style sheet as text -----

    [Fact]
    public void StatusChip_HasAButtonOf44By44AndASmallerPillInside()
    {
        // Task 3.Rc-2 (rule R7): the tap area is at least 44 x 44 dp, but the chip must not LOOK bigger than before (36 px pill).
        Assert.Equal(44, Pixels(Property(Shared, ".status-chip", "min-height")));
        Assert.Equal(44, Pixels(Property(Shared, ".status-chip", "min-width")));
        Assert.Equal("none", Property(Shared, ".status-chip", "background"));
        Assert.Equal("0", Property(Shared, ".status-chip", "border"));
        Assert.Equal(36, Pixels(Property(Shared, ".status-chip-pill", "min-height")));
    }

    [Fact]
    public void SharedViewerRules_AskForTheRoomOfTheBarsOnlyThroughTheSafeVariable()
    {
        Assert.DoesNotContain("env(safe-area-inset-top", Shared.Replace("--safe-top: env(safe-area-inset-top", ""));
        Assert.Contains("var(--safe-top)", Shared);
    }

    // A rule that starts with this selector: ".cell {" or ".cell," (but not ".cell-video {").
    private static bool DefinesRule(string css, string selector) =>
        Regex.IsMatch(css, @"(^|\n)\s*" + Regex.Escape(selector) + @"\s*[{,]");

    // The value of one property in the first plain rule of a selector, for example "gap" in ".month-cells".
    private static string Property(string css, string selector, string name)
    {
        var rule = Regex.Match(css, @"(^|\n)" + Regex.Escape(selector) + @"\s*\{(?<body>[^}]*)\}");
        Assert.True(rule.Success, $"{selector} was not found");
        var property = Regex.Match(rule.Groups["body"].Value, @"(^|[\s;{])" + Regex.Escape(name) + @"\s*:\s*(?<value>[^;]+);");
        Assert.True(property.Success, $"{selector} has no {name}");
        return property.Groups["value"].Value.Trim();
    }

    private static double Pixels(string value)
    {
        var number = PixelsPattern().Match(value);
        Assert.True(number.Success, $"'{value}' is not a size in pixels");
        return double.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^([0-9.]+)px$")]
    private static partial Regex PixelsPattern();
}
