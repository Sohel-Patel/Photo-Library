using System.Text.RegularExpressions;
using PhotoLibrary.UI.Tests.Styles;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// Task 3.4c: the shared pieces that show "Server is on / off" (the chip, the calm box) and the way the grids use the watch. They
/// are Razor and CSS files, so these tests read them as plain text. The web app has no watch and must look exactly as before.
/// </summary>
public sealed partial class ServerStatusScreensTests
{
    private static string Ui(params string[] path) => RepoFiles.Read(["src", "PhotoLibrary.UI", .. path]);

    private static string Grid => Ui("Components", "Timeline", "TimelineGrid.razor");

    private static string TrashGrid => Ui("Components", "Trash", "TrashGrid.razor");

    [Fact]
    public void TheWatch_IsOptional_SoTheWebAppDoesNotHaveToRegisterOne()
    {
        // The grids and the chip ask the service provider (like BackController): no watch means no chip, no calm box, no change.
        foreach (var file in new[] { Grid, TrashGrid, Ui("Components", "Status", "ServerStatusChip.razor"), Ui("Components", "Status", "ServerOffBox.razor") })
        {
            Assert.Contains("Services.GetService(typeof(ServerStatusWatch)) as ServerStatusWatch", file);
            Assert.DoesNotContain("@inject ServerStatusWatch", file);
        }

        Assert.DoesNotContain("ServerStatusWatch", RepoFiles.Read("src", "PhotoLibrary.Web", "Program.cs"));
        Assert.Contains("@if (_watch is not null)", Ui("Components", "Status", "ServerStatusChip.razor")); // no watch: draws nothing
    }

    [Theory]
    [InlineData("TimelineGrid")]
    [InlineData("TrashGrid")]
    public void TheGrids_LoadWhatFailedAgain_WhenTheServerIsBack(string which)
    {
        var grid = which == "TimelineGrid" ? Grid : TrashGrid;

        Assert.Contains("_watch.CameBackOnline += OnCameBackOnline;", grid);
        Assert.Contains("_watch.CameBackOnline -= OnCameBackOnline;", grid);
        Assert.Contains("_state.RetryFailedAsync(_stop.Token)", grid);
    }

    [Theory]
    [InlineData("TimelineGrid")]
    [InlineData("TrashGrid")]
    public void TheGrids_ShowACalmBoxInsteadOfTheRedErrorBox_OnlyWithAWatchThatIsNotOn(string which)
    {
        var grid = which == "TimelineGrid" ? Grid : TrashGrid;

        Assert.Contains("private bool ServerMayBeOff => _watch is not null && _watch.Status != ServerStatus.On;", grid);
        Assert.Matches(@"@if \(ServerMayBeOff\)\s*\{[^}]*<ServerOffBox />", grid);
        Assert.Contains("class=\"error-box\" role=\"alert\"", grid); // the web app (and a server that is on) still get the red box
    }

    [Fact]
    public void AMonthThatCannotLoad_IsCalmOnlyWhenTheGridHasAWatch()
    {
        var month = Ui("Components", "Timeline", "MonthSection.razor");

        Assert.Matches(@"\[Parameter\]\s+public bool Calm \{ get; set; \}", month); // default false: the web app keeps its red text
        Assert.Contains("Calm=\"@(_watch is not null)\"", Grid);
        Assert.Contains("ServerOff=\"@(_watch?.Status == ServerStatus.Off)\"", Grid);
        // A month must be drawn again when the server goes off or comes back, not only when its photos change.
        Assert.Contains("_drawnCalm == Calm && _drawnOff == ServerOff", month);
    }

    [Fact]
    public void AMonthWithAMessage_IsNeverTooLowForTheTryAgainButton()
    {
        // A month with one item is only one row high, but its message and "Try again" button can be taller. The grey blocks cut
        // off what is outside them (overflow hidden), so a fixed height would clip the button. With a message the height is only
        // a minimum; without one it stays a fixed height (so the page height does not change while photos load).
        var month = Ui("Components", "Timeline", "MonthSection.razor");

        Assert.Contains("(Month.Error is null ? \"height:\" : \"min-height:\") + Px(pixels)", month);
        Assert.Contains("style=\"@HeightStyle(Layout.HeightFor(Month.Count))\"", month);
        Assert.Contains("style=\"@HeightStyle(Layout.RestHeight(Month.Count, Month.Items.Count))\"", month);
        Assert.DoesNotContain("style=\"height:", month); // no block may keep a fixed height when it shows a message
    }


    [Fact]
    public void TheGridScript_DoesNothingWhenThePageWasLeftBeforeTheGridWasReady()
    {
        var script = Ui("wwwroot", "js", "timeline.js");

        // A grid element that is already gone must not make "observe" fail (it showed the red error bar of the app).
        Assert.Contains("if (!(root instanceof Node))", script);
        Assert.Contains("return { dispose() {} };", script);
        // And the .NET side does not fail when it let go of its own reference while "start" was still on its way.
        Assert.Contains("catch (ObjectDisposedException) when (_disposed)", Grid);
    }

    [Theory]
    [InlineData("TimelineGrid", ".timeline-grid")]
    [InlineData("TrashGrid", ".trash-grid")]
    public void TheGrids_AskAgainForThumbnailsThatFailedWhileTheServerWasOff(string which, string container)
    {
        var grid = which == "TimelineGrid" ? Grid : TrashGrid;
        var script = Ui("wwwroot", "js", "timeline.js");

        Assert.Contains($"\"retryBrokenImages\", \"{container}\"", grid);
        // Only pictures that really failed are touched (finished with no pixels); a lazy picture that has not started is left alone.
        Assert.Contains("export function retryBrokenImages(containerSelector)", script);
        Assert.Contains("img.complete && img.naturalWidth === 0", script);
    }

    [Fact]
    public void TheChip_AsksTheServerWhenTapped_AndOffIsNotRed()
    {
        var chip = Ui("Components", "Status", "ServerStatusChip.razor");
        var css = Ui("wwwroot", "css", "photolibrary.css");

        Assert.Contains("@onclick=\"CheckNowAsync\"", chip);
        Assert.Contains("_watch.CheckNowAsync(CancellationToken.None)", chip);

        var dot = Regex.Match(css, @"\.status-dot \{[^}]*\}").Value;
        var calmBox = Regex.Match(css, @"\.calm-box \{[^}]*\}").Value;
        Assert.NotEmpty(dot);
        Assert.NotEmpty(calmBox);
        Assert.DoesNotContain("danger", dot);
        Assert.DoesNotContain("danger", calmBox);
        Assert.DoesNotContain("red", dot + calmBox, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".month-error.month-calm", css);
    }

    [Fact]
    public void TheCalmBoxWords_AreTheOnesFromThePlan()
    {
        var box = Ui("Components", "Status", "ServerOffBox.razor");

        Assert.Contains("Your server is off or not on this network. Your photos appear here when it is back.", box);
        Assert.Contains("Last seen @lastSeen", box);
        Assert.Contains(">Check now</button>", box);
    }
}
