using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;
using PhotoLibrary.UI.Viewer;

namespace PhotoLibrary.UI.Tests.Viewer;

/// <summary>
/// Task 3.3e: the viewer draws the shown item and its two neighbours, so a swipe can slide to them (the page moves them with the
/// finger). These tests are about WHICH slides there are, and about loading the neighbours in the background.
/// </summary>
public sealed class ViewerSlidesTests : IDisposable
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

    private async Task<MonthState> LoadMonthAsync(TimelineState timeline, string key)
    {
        timeline.SetNear(key, true);
        await timeline.LoadPendingAsync(_ct);
        timeline.SetNear(key, false);
        return timeline.Months.Single(month => month.Key == key);
    }

    private async Task<MonthState> OpenAsync(TimelineState timeline, ViewerState viewer, string key, int index)
    {
        var month = await LoadMonthAsync(timeline, key);
        Assert.True(viewer.Open(month.Items[index].Id));
        return month;
    }

    private static Guid[] IdsOf(ViewerState viewer) => [.. viewer.Slides.Select(slide => slide.Asset.Id)];

    private static int[] OffsetsOf(ViewerState viewer) => [.. viewer.Slides.Select(slide => slide.Offset)];

    // ----- Which slides there are -----

    [Fact]
    public async Task InTheMiddle_ThereAreThreeSlides_BeforeShownAfter()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 2);

        Assert.Equal([-1, 0, 1], OffsetsOf(viewer));
        Assert.Equal([month.Items[1].Id, month.Items[2].Id, month.Items[3].Id], IdsOf(viewer));
    }

    [Fact]
    public async Task TheNewestItem_HasNoSlideBefore()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 0);

        Assert.Equal([0, 1], OffsetsOf(viewer));
    }

    [Fact]
    public async Task TheOldestItem_HasNoSlideAfter()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 4);

        Assert.Equal([-1, 0], OffsetsOf(viewer));
    }

    [Fact]
    public async Task AClosedViewer_HasNoSlides()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 2);

        viewer.Close();

        Assert.Empty(viewer.Slides);
    }

    [Fact]
    public async Task TheShownSlide_IsTheCurrentItem()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 2);

        var shown = Assert.Single(viewer.Slides, slide => slide.IsCurrent);

        Assert.Equal(viewer.Current!.Id, shown.Asset.Id);
        Assert.Equal(0, shown.Offset);
    }

    [Fact]
    public async Task AtTheEndOfAMonth_TheSlideAfter_IsTheFirstItemOfTheNextMonth()
    {
        Library.Months.AddRange([new("2026-12", 2), new("2026-11", 2)]);
        var (timeline, viewer) = await StartAsync();
        var november = await LoadMonthAsync(timeline, "2026-11");
        await OpenAsync(timeline, viewer, "2026-12", 1);

        Assert.Equal(november.Items[0].Id, viewer.Slides.Single(slide => slide.Offset == 1).Asset.Id);
    }

    [Fact]
    public async Task AtTheStartOfAMonth_TheSlideBefore_IsTheLastItemOfTheNewerMonth()
    {
        Library.Months.AddRange([new("2026-12", 3), new("2026-11", 2)]);
        var (timeline, viewer) = await StartAsync();
        var december = await LoadMonthAsync(timeline, "2026-12");
        await OpenAsync(timeline, viewer, "2026-11", 0);

        Assert.Equal(december.Items[2].Id, viewer.Slides.Single(slide => slide.Offset == -1).Asset.Id);
    }

    [Fact]
    public async Task ANeighbourThatIsNotLoadedYet_HasNoSlide()
    {
        Library.PageSize = 2;
        Library.Months.AddRange([new("2026-12", 4), new("2026-11", 2)]);
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1); // the last item of the first page

        Assert.Equal([-1, 0], OffsetsOf(viewer)); // the next one is still on the server
    }

    [Fact]
    public async Task AfterNext_TheSlidesMoveOnByOne()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);

        await viewer.NextAsync(_ct);

        Assert.Equal([month.Items[1].Id, month.Items[2].Id, month.Items[3].Id], IdsOf(viewer));
    }

    [Fact]
    public async Task ANeighbourVideoWithAPoster_OffersOnlyThePoster_ForTheSlide()
    {
        Library.Months.Add(new("2026-12", 4, Videos: 1, VideosWithPoster: 1)); // item 0 is a video with a poster
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        var before = viewer.Slides.Single(slide => slide.Offset == -1);

        Assert.Equal(ViewerKind.Video, before.Kind);
        Assert.Equal(FakeTimeline.PreviewLink("2026-12", 0), before.PosterUrl);
        Assert.Equal(FakeTimeline.SmallLink("2026-12", 0), before.PosterPlaceholderUrl);
        Assert.False(before.IsCurrent); // the page gives only the SHOWN item a video player
    }

    [Fact]
    public async Task APhotoSlide_HasItsSmallThumbnailAndPreview()
    {
        Library.Months.Add(new("2026-12", 4));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        var after = viewer.Slides.Single(slide => slide.Offset == 1);

        Assert.Equal(ViewerKind.Photo, after.Kind);
        Assert.Equal(FakeTimeline.SmallLink("2026-12", 2), after.PlaceholderUrl);
        Assert.Equal(FakeTimeline.PreviewLink("2026-12", 2), after.PreviewUrl);
    }

    [Fact]
    public async Task APhotoWithoutThumbnails_IsASlideWithNoPicture()
    {
        Library.Months.Add(new("2026-12", 4, Pending: 3)); // items 0 to 2 have no thumbnails yet
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        var after = viewer.Slides.Single(slide => slide.Offset == 1);

        Assert.Equal(ViewerKind.PhotoWithoutPreview, after.Kind);
        Assert.Null(after.PreviewUrl);
        Assert.Null(after.PlaceholderUrl);
    }

    // ----- Loading the neighbours in the background -----

    [Fact]
    public async Task Prepare_WhenBothNeighboursAreThere_AsksNothing()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 2);
        var requests = Library.PageRequests.Count;

        await viewer.PrepareNeighboursAsync(_ct);

        Assert.Equal(requests, Library.PageRequests.Count);
    }

    [Fact]
    public async Task Prepare_LoadsTheNextPageOfTheMonth()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1); // the last item of the first page

        await viewer.PrepareNeighboursAsync(_ct);

        Assert.Equal("after-1", Library.PageRequests[^1].Cursor);
        Assert.Equal(month.Items[1].Id, viewer.Current!.Id); // the shown item did not change
        Assert.Equal([-1, 0, 1], OffsetsOf(viewer));
        Assert.Equal(month.Items[2].Id, viewer.Slides.Single(slide => slide.Offset == 1).Asset.Id);
    }

    [Fact]
    public async Task Prepare_LoadsTheFirstPageOfTheNextMonth()
    {
        Library.Months.AddRange([new("2026-12", 2), new("2026-11", 3)]);
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);
        Assert.DoesNotContain(Library.PageRequests, request => request.Month == "2026-11");

        await viewer.PrepareNeighboursAsync(_ct);

        var november = timeline.Months.Single(month => month.Key == "2026-11");
        Assert.Equal(november.Items[0].Id, viewer.Slides.Single(slide => slide.Offset == 1).Asset.Id);
    }

    [Fact]
    public async Task Prepare_LoadsTheWholeNewerMonth_ToFindItsLastItem()
    {
        Library.PageSize = 2;
        Library.Months.AddRange([new("2026-12", 5), new("2026-11", 3)]);
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-11", 0); // only November is loaded

        await viewer.PrepareNeighboursAsync(_ct);

        var december = timeline.Months.Single(month => month.Key == "2026-12");
        Assert.True(december.IsComplete);
        Assert.Equal(december.Items[4].Id, viewer.Slides.Single(slide => slide.Offset == -1).Asset.Id);
    }

    [Fact]
    public async Task Prepare_ShowsNoLoadingMessage_AndTellsThePageWhenANeighbourArrived()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);
        var loadingSeen = false;
        var changes = 0;
        viewer.Changed += () =>
        {
            changes++;
            loadingSeen |= viewer.IsLoading;
        };

        await viewer.PrepareNeighboursAsync(_ct);

        Assert.False(loadingSeen); // "Loading..." is for the person's own press, not for this
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task Prepare_OnAClosedViewer_DoesNothing()
    {
        Library.Months.Add(new("2026-12", 5));
        var (_, viewer) = await StartAsync();

        await viewer.PrepareNeighboursAsync(_ct);

        Assert.DoesNotContain(Library.PageRequests, request => request.Month == "2026-12");
        Assert.False(viewer.IsOpen);
    }

    [Fact]
    public async Task Prepare_WhenTheViewerIsClosedMeanwhile_DoesNotOpenItAgain()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);
        Library.PageGate = new TaskCompletionSource();
        var preparing = viewer.PrepareNeighboursAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.PageRequests.Count == 2);

        viewer.Close(); // closed while the page is on its way
        Library.PageGate.SetResult();
        await preparing;

        Assert.False(viewer.IsOpen);
        Assert.Empty(viewer.Slides);
    }

    [Fact]
    public async Task Prepare_WhenThePageCannotBeLoaded_LeavesTheViewerAloneWithoutAnError()
    {
        Library.Months.AddRange([new("2026-12", 2), new("2026-11", 2)]);
        var (timeline, viewer) = await StartAsync();
        var december = await OpenAsync(timeline, viewer, "2026-12", 1);
        Library.MonthsThatFail.Add("2026-11");

        await viewer.PrepareNeighboursAsync(_ct);

        Assert.Null(viewer.Error); // the viewer's own message is for the person's press
        Assert.Equal(december.Items[1].Id, viewer.Current!.Id);
        Assert.Equal([-1, 0], OffsetsOf(viewer)); // no neighbour yet: the swipe then works as before
        Assert.True(viewer.CanGoNext);
    }

    [Fact]
    public async Task Prepare_AMovePressedMeanwhile_StillWorks()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        Library.PageGate = new TaskCompletionSource();
        var preparing = viewer.PrepareNeighboursAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.PageRequests.Count == 2);

        var pressing = viewer.NextAsync(_ct); // waits for the same page lock
        Library.PageGate.SetResult();
        await preparing;
        await pressing;

        Assert.Equal(month.Items[2].Id, viewer.Current!.Id);
        Assert.Null(viewer.Error);
    }
}
