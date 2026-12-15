using System.Text.RegularExpressions;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// T20, finding 1: every tab of the app opens at once, also when the server is off. A Blazor page is drawn the first time when its start
/// method first waits for something; after that it is drawn again only when the WHOLE start method is done. The Settings tab used to
/// wait for a local read first and then for the server, so the person saw an empty page for 30 to 40 seconds. These tests read the page
/// files as text (the app cannot run on the PC): the Settings and Backup tabs start with a plain, NOT async, OnInitialized that only
/// starts the work. The grids of Photos and Trash are drawn for real in PhotoLibrary.UI.Tests (TabsDrawAtOnceTests).
/// </summary>
public sealed partial class TabsDrawAtOnceTests
{
    private static string Page(string file) => MobileProjectFiles.Read("Components", "Pages", file);

    // The text of one method: from its name to the first line that is only "    }".
    private static string Method(string page, string name)
    {
        var start = page.IndexOf(name, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{name} was not found");
        var end = page.IndexOf("\n    }", start, StringComparison.Ordinal);
        return page[start..end];
    }

    [Theory]
    [InlineData("Settings.razor")]
    [InlineData("Backup.razor")]
    public void TabPage_StartsWithAPlainOnInitialized_ThatWaitsForNothing(string file)
    {
        var page = Page(file);

        Assert.DoesNotContain("Task OnInitializedAsync", page);
        var start = Method(page, "protected override void OnInitialized()");
        Assert.DoesNotContain("await ", start);
    }

    [Fact]
    public void SettingsPage_StartsTheServerQuestionsInTheBackground_AndShowsChecking()
    {
        var page = Page("Settings.razor");
        var start = Method(page, "protected override void OnInitialized()");

        Assert.Contains("_details.Start();", start);
        Assert.Contains("_details.View(Watch.Status)", page);
        Assert.Contains("data-testid=\"home-user-checking\">@SettingsDetails.CheckingUser", page);
        Assert.Contains("data-testid=\"home-free-space-checking\">@SettingsDetails.CheckingRoom", page);
        Assert.DoesNotContain("_ready", page); // nothing hides the page until an answer came
    }

    [Fact]
    public void SettingsPage_DrawsAgainWhenAnAnswerComes_AndGoesToLoginWhenTheLoginEnded()
    {
        var page = Page("Settings.razor");

        Assert.Contains("_details.Changed += OnDetailsChanged;", page);
        Assert.Contains("_details.Changed -= OnDetailsChanged;", page);
        Assert.Matches(new Regex(@"if \(_details\.LoginEnded\)\s*\{\s*Navigation\.NavigateTo\(""login"", replace: true\);"), page);
    }

    [Fact]
    public void BackupPage_ReadsTheCountsAndAsksTheServer_SideBySide_AfterTheFirstDraw()
    {
        var start = Method(Page("Backup.razor"), "protected override void OnInitialized()");

        Assert.Contains("Build();", start); // the first draw already has a screen
        Assert.Contains("_ = InvokeAsync(ReadCountsAsync);", start);
        Assert.Contains("_ = InvokeAsync(LoadRoomAsync);", start);
    }

    [Fact]
    public void BackupPage_DrawsTheCountsAsSoonAsTheyAreRead()
    {
        var read = Method(Page("Backup.razor"), "private async Task ReadCountsAsync()");

        Assert.Contains("await InvokeAsync(StateHasChanged);", read);
    }

    [Theory]
    [InlineData("Photos.razor")]
    [InlineData("Trash.razor")]
    public void PhotosAndTrashPages_HaveNoStartCodeOfTheirOwn(string file)
    {
        // They only hold the title and the grid; the grid's first draw is tested for real in PhotoLibrary.UI.Tests.
        Assert.DoesNotContain("@code", Page(file));
    }

    [Fact]
    public void TabsLayout_AsksTheServerNothing_BeforeItDrawsThePage()
    {
        var layout = MobileProjectFiles.Read("Components", "Layout", "TabsLayout.razor");

        // Only the saved login is read (on the phone); no client that talks to the server is used here.
        Assert.DoesNotContain("ApiClient", layout);
        Assert.DoesNotContain("StatusClient", layout);
        Assert.DoesNotContain("CheckNowAsync", layout);
    }
}
