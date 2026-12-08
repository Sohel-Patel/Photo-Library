using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;
using PhotoLibrary.UI.Viewer;

namespace PhotoLibrary.UI.Tests.Viewer;

/// <summary>
/// Task 3.3f-1: a single tap on the picture hides the top bar (and the arrows on a computer), and a second tap shows them again.
/// These are the rules, in plain C#. Finding the tap (and the single / double tap rule) is in viewer.js; the check on a computer
/// and on the phone tries it with real taps.
/// </summary>
public sealed class ViewerControlsTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly CancellationToken _ct = CancellationToken.None;

    public void Dispose() => _app.Dispose();

    private FakeTimeline Library => _app.Server.Timeline;

    private async Task<(TimelineState Timeline, ViewerState Viewer)> StartAsync()
    {
        await _app.LoginAsync();
        var timeline = new TimelineState(new TimelineClient(_app.Api));
        await timeline.LoadMonthsAsync(_ct);
        return (timeline, new ViewerState(timeline, new TrashClient(_app.Api)));
    }

    private async Task<MonthState> OpenAsync(TimelineState timeline, ViewerState viewer, string key, int index)
    {
        timeline.SetNear(key, true);
        await timeline.LoadPendingAsync(_ct);
        timeline.SetNear(key, false);
        var month = timeline.Months.Single(m => m.Key == key);
        Assert.True(viewer.Open(month.Items[index].Id));
        return month;
    }

    [Fact]
    public async Task NewViewer_ShowsTheBar()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        Assert.False(viewer.ControlsHidden);
    }

    [Fact]
    public async Task Tap_HidesTheBar_AndASecondTapShowsItAgain()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        Assert.True(viewer.ToggleControls());
        Assert.True(viewer.ControlsHidden);

        Assert.True(viewer.ToggleControls());
        Assert.False(viewer.ControlsHidden);
    }

    [Fact]
    public async Task HiddenBar_StaysHidden_WhenMovingToTheNextPhoto()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);
        viewer.ToggleControls();

        await viewer.NextAsync(_ct);
        Assert.True(viewer.ControlsHidden);

        await viewer.PreviousAsync(_ct);
        await viewer.PreviousAsync(_ct);
        Assert.True(viewer.ControlsHidden);
    }

    [Fact]
    public async Task HiddenBar_IsShownAgain_WhenTheViewerOpensAgain()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        viewer.ToggleControls();

        viewer.Close();
        Assert.True(viewer.Open(month.Items[2].Id));

        Assert.False(viewer.ControlsHidden);
    }

    [Fact]
    public async Task HiddenBar_IsShownAgain_WhenTheViewerOpensOnAnotherPhotoWithoutClosing()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        viewer.ToggleControls();

        Assert.True(viewer.Open(month.Items[3].Id));

        Assert.False(viewer.ControlsHidden);
    }

    [Fact]
    public async Task Video_AlwaysShowsTheBar_AndATapDoesNothing()
    {
        Library.Months.Add(new("2026-12", 4, Videos: 1, VideosWithPoster: 1)); // item 0 is a video
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 0);
        Assert.Equal(ViewerKind.Video, viewer.Kind);

        Assert.False(viewer.ToggleControls());

        Assert.False(viewer.ControlsHidden);
    }

    [Fact]
    public async Task HiddenBar_ShowsOnAVideo_AndIsHiddenAgainOnThePhotoAfterIt()
    {
        Library.Months.Add(new("2026-12", 4, Videos: 1, VideosWithPoster: 1)); // item 0 is a video
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);
        viewer.ToggleControls();

        await viewer.PreviousAsync(_ct); // to the video
        Assert.False(viewer.ControlsHidden);

        await viewer.NextAsync(_ct); // back to the photo
        Assert.True(viewer.ControlsHidden);
    }

    [Fact]
    public async Task ShowControls_ShowsAHiddenBar_AndDoesNothingWhenItIsShown()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        Assert.False(viewer.ShowControls());

        viewer.ToggleControls();
        Assert.True(viewer.ShowControls());
        Assert.False(viewer.ControlsHidden);
    }

    [Fact]
    public void ClosedViewer_IgnoresTapsAndKeys()
    {
        var viewer = new ViewerState(new TimelineState(new TimelineClient(_app.Api)), new TrashClient(_app.Api));

        Assert.False(viewer.ToggleControls());
        Assert.False(viewer.ShowControls());
        Assert.False(viewer.ControlsHidden);
    }
}
