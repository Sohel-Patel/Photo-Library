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
    [InlineData(".timeline-head")]
    [InlineData(".month-select")]
    [InlineData(".selection-bar")]
    [InlineData(".undo-message")]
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

        Assert.Equal(GridLayout.Gap, Pixels(gap));
    }

    [Fact]
    public void MonthHeader_GrowsWithBigText_AndIsNotPartOfTheGridMaths()
    {
        // Task 3.Rd: a fixed 40 px header cut the month title at 200 % text. The header is in the normal flow above the block that
        // GridLayout measures, so it may grow: a minimum height, no fixed height, no clipping, and the title may wrap.
        var body = RuleBody(Shared, ".month-header");

        Assert.Equal(40, Pixels(Property(Shared, ".month-header", "min-height")));
        Assert.DoesNotMatch(@"(^|[\s;{])height\s*:", body);
        Assert.DoesNotContain("overflow", body, StringComparison.Ordinal);
        Assert.DoesNotContain("nowrap", body, StringComparison.Ordinal);
        Assert.Contains("flex-wrap: wrap", body, StringComparison.Ordinal);
        Assert.Contains("padding: 4px 0", body, StringComparison.Ordinal); // so the title never touches the photos
    }

    [Theory]
    [InlineData("Web")]
    [InlineData("Mobile")]
    public void BothApps_FollowTheTextSizeOfThePerson(string app)
    {
        // Task 3.Rd: no fixed 16 px on html; 100 % is the person's own size (the browser's, or Android's font size).
        var css = app == "Web" ? WebCss : MobileCss;

        Assert.Equal("100%", Property(css, "html", "font-size"));
        Assert.DoesNotMatch(@"html\s*,\s*body\s*\{[^}]*font-size", css);
    }

    [Fact]
    public void QuestionDialog_NeverGetsTallerThanTheWindow_AndOnlyItsMessageScrolls()
    {
        Assert.Contains("max-height: calc(100dvh - 32px)", RuleBody(Shared, ".confirm-dialog"), StringComparison.Ordinal);
        Assert.Equal("auto", Property(Shared, ".confirm-message", "overflow-y"));
        Assert.Equal("none", Property(Shared, ".confirm-title", "flex"));
        Assert.Equal("none", Property(Shared, ".confirm-buttons", "flex"));
        Assert.Contains("display: flex", RuleBody(Shared, ".confirm-dialog[open]"), StringComparison.Ordinal);
        // Not on the closed dialog: a closed <dialog> must stay hidden.
        Assert.DoesNotContain("display", RuleBody(Shared, ".confirm-dialog"), StringComparison.Ordinal);
    }

    [Fact]
    public void WebHeading_HasRoomForBigText()
    {
        // 3.R-web at a 24 px and 32 px browser text size: with line-height 1.25 the letters were taller than the heading's box.
        Assert.Equal("1.35", Regex.Match(Property(WebCss, "h1", "line-height"), @"^[0-9.]+").Value);
    }

    [Fact]
    public void WizardCheckboxRow_IsAtLeast44PixelsTall()
    {
        Assert.Equal(44, Pixels(Property(WebCss, ".checkbox-label", "min-height")));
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
    private static string RuleBody(string css, string selector)
    {
        var rule = Regex.Match(css, @"(^|\n)" + Regex.Escape(selector) + @"\s*\{(?<body>[^}]*)\}");
        Assert.True(rule.Success, $"{selector} was not found");
        return rule.Groups["body"].Value;
    }

    private static string Property(string css, string selector, string name)
    {
        var property = Regex.Match(RuleBody(css, selector), @"(^|[\s;{])" + Regex.Escape(name) + @"\s*:\s*(?<value>[^;]+);");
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
