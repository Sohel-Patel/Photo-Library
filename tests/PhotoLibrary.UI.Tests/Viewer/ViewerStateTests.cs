using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;
using PhotoLibrary.UI.Viewer;

namespace PhotoLibrary.UI.Tests.Viewer;

/// <summary>The rules of the photo viewer: what it shows, and how next and previous move over pages and months.</summary>
public sealed class ViewerStateTests : IDisposable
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

    // Loads the first page of a month, like the grid does when the month is on the screen.
    private async Task<MonthState> LoadMonthAsync(TimelineState timeline, string key)
    {
        timeline.SetNear(key, true);
        await timeline.LoadPendingAsync(_ct);
        timeline.SetNear(key, false);
        return timeline.Months.Single(month => month.Key == key);
    }

    // Loads the month and opens the viewer on one of its photos.
    private async Task<MonthState> OpenAsync(TimelineState timeline, ViewerState viewer, string key, int index)
    {
        var month = await LoadMonthAsync(timeline, key);
        Assert.True(viewer.Open(month.Items[index].Id));
        return month;
    }

    // ----- What it shows -----

    [Fact]
    public async Task Open_ShowsTheClickedPhoto()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await LoadMonthAsync(timeline, "2026-12");

        var opened = viewer.Open(month.Items[2].Id);

        Assert.True(opened);
        Assert.True(viewer.IsOpen);
        Assert.Equal(month.Items[2].Id, viewer.Current!.Id);
    }

    [Fact]
    public async Task Open_APhotoThatIsNotLoaded_DoesNothing()
    {
        Library.Months.Add(new("2026-12", 5));
        var (_, viewer) = await StartAsync();

        var opened = viewer.Open(Guid.NewGuid());

        Assert.False(opened);
        Assert.False(viewer.IsOpen);
        Assert.Null(viewer.Current);
    }

    [Fact]
    public async Task ReadyPhoto_ShowsTheSmallThumbnailFirst_ThenThePreview()
    {
        Library.Months.Add(new("2026-12", 3));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        Assert.Equal(ViewerKind.Photo, viewer.Kind);
        Assert.Equal(FakeTimeline.SmallLink("2026-12", 1), viewer.PlaceholderUrl);
        Assert.Equal(FakeTimeline.PreviewLink("2026-12", 1), viewer.PreviewUrl);
        Assert.Null(viewer.VideoUrl);
    }

    [Fact]
    public async Task PhotoWithoutThumbnails_SaysNoPreviewYet_ButCanBeDownloaded()
    {
        Library.Months.Add(new("2026-12", 3, Pending: 2));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 0);

        Assert.Equal(ViewerKind.PhotoWithoutPreview, viewer.Kind);
        Assert.Null(viewer.PlaceholderUrl);
        Assert.Null(viewer.PreviewUrl);
        Assert.NotNull(viewer.DownloadUrl);
    }

    [Fact]
    public async Task Video_PlaysTheOriginalLink()
    {
        Library.Months.Add(new("2026-12", 3, Videos: 1));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 0);

        Assert.Equal(ViewerKind.Video, viewer.Kind);
        Assert.Equal(viewer.Current!.Urls.Original, viewer.VideoUrl);
        Assert.Null(viewer.PreviewUrl);
    }

    [Fact]
    public async Task VideoWithPoster_ShowsThePreviewAsPoster_AndTheSmallOneFirst()
    {
        Library.Months.Add(new("2026-12", 3, Videos: 1, VideosWithPoster: 1));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 0);

        Assert.Equal(ViewerKind.Video, viewer.Kind);
        Assert.Equal(FakeTimeline.PreviewLink("2026-12", 0), viewer.PosterUrl);
        Assert.Equal(FakeTimeline.SmallLink("2026-12", 0), viewer.PosterPlaceholderUrl);
        Assert.Equal(viewer.Current!.Urls.Original, viewer.VideoUrl); // the video itself is still the original
    }

    [Fact]
    public async Task VideoWithoutPoster_HasNoPoster()
    {
        Library.Months.Add(new("2026-12", 3, Videos: 1)); // the video is Pending
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 0);

        Assert.Equal(ViewerKind.Video, viewer.Kind);
        Assert.Null(viewer.PosterUrl);
        Assert.Null(viewer.PosterPlaceholderUrl);
    }

    [Fact]
    public async Task Photo_HasNoPosterLinks()
    {
        Library.Months.Add(new("2026-12", 3));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        Assert.Null(viewer.PosterUrl);
        Assert.Null(viewer.PosterPlaceholderUrl);
    }

    [Fact]
    public async Task Download_UsesTheOriginalLinkAndFileName()
    {
        Library.Months.Add(new("2026-12", 3));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 2);

        Assert.Equal(viewer.Current!.Urls.Original, viewer.DownloadUrl);
        Assert.Equal("2026-12-2.jpg", viewer.FileName);
    }

    [Fact]
    public async Task DateText_IsEnglishDayDateAndTime()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 0); // the pretend library: 1 December 2026, 12:05

        Assert.Equal("Tuesday 1 December 2026, 12:05", viewer.DateText);
    }

    // ----- Next and previous -----

    [Fact]
    public async Task Next_GoesToTheOlderPhotoInTheSameMonth()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 0);

        await viewer.NextAsync(_ct);

        Assert.Equal(month.Items[1].Id, viewer.Current!.Id);
        Assert.Single(Library.PageRequests); // nothing more was loaded
    }

    [Fact]
    public async Task Next_AtTheEndOfALoadedPage_LoadsTheNextPageWithTheCursor()
    {
        Library.PageSize = 3;
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 2); // the last photo of the first page

        await viewer.NextAsync(_ct);

        Assert.Equal(2, Library.PageRequests.Count);
        Assert.Equal("after-2", Library.PageRequests[1].Cursor);
        Assert.Equal(month.Items[3].Id, viewer.Current!.Id);
        Assert.Equal(5, month.Items.Count); // the second page brought the last 2 photos
    }

    [Fact]
    public async Task Next_AtTheEndOfAMonth_GoesToTheFirstPhotoOfTheNextMonth()
    {
        Library.Months.AddRange([new("2026-12", 2), new("2026-11", 2)]);
        var (timeline, viewer) = await StartAsync();
        await LoadMonthAsync(timeline, "2026-11");
        await OpenAsync(timeline, viewer, "2026-12", 1);

        await viewer.NextAsync(_ct);

        var november = timeline.Months.Single(month => month.Key == "2026-11");
        Assert.Equal(november.Items[0].Id, viewer.Current!.Id);
    }

    [Fact]
    public async Task Next_IntoAMonthNotLoadedYet_LoadsItFirst()
    {
        Library.Months.AddRange([new("2026-12", 2), new("2026-11", 2)]);
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);
        Assert.DoesNotContain(Library.PageRequests, request => request.Month == "2026-11");

        await viewer.NextAsync(_ct);

        Assert.Single(Library.PageRequests, request => request.Month == "2026-11");
        var november = timeline.Months.Single(month => month.Key == "2026-11");
        Assert.Equal(november.Items[0].Id, viewer.Current!.Id);
    }

    [Fact]
    public async Task Previous_AtTheStartOfAMonth_GoesToTheLastPhotoOfTheNewerMonth()
    {
        Library.PageSize = 2;
        Library.Months.AddRange([new("2026-12", 5), new("2026-11", 3)]);
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-11", 0); // only November is loaded

        await viewer.PreviousAsync(_ct);

        var december = timeline.Months.Single(month => month.Key == "2026-12");
        Assert.True(december.IsComplete); // all 3 pages, to find the last photo
        Assert.Equal(3, Library.PageRequests.Count(request => request.Month == "2026-12"));
        Assert.Equal(december.Items[4].Id, viewer.Current!.Id);
    }

    [Fact]
    public async Task NewestPhoto_HasNoPrevious()
    {
        Library.Months.AddRange([new("2026-12", 3), new("2026-11", 3)]);
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 0);

        Assert.False(viewer.CanGoPrevious);
        Assert.True(viewer.CanGoNext);

        await viewer.PreviousAsync(_ct); // pressing it anyway changes nothing

        Assert.Equal(month.Items[0].Id, viewer.Current!.Id);
        Assert.Null(viewer.Error);
    }

    [Fact]
    public async Task OldestPhoto_HasNoNext()
    {
        Library.Months.AddRange([new("2026-12", 3), new("2026-11", 3)]);
        var (timeline, viewer) = await StartAsync();
        await LoadMonthAsync(timeline, "2026-12");
        var oldestMonth = await OpenAsync(timeline, viewer, "2026-11", 2);

        Assert.False(viewer.CanGoNext);
        Assert.True(viewer.CanGoPrevious);

        await viewer.NextAsync(_ct);

        Assert.Equal(oldestMonth.Items[2].Id, viewer.Current!.Id);
        Assert.Null(viewer.Error);
    }

    [Fact]
    public async Task PressingNextWhileLoading_IsIgnored()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 4));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1); // the last photo of the first page

        Library.PageGate = new TaskCompletionSource(); // the second page will hang on the way
        var firstPress = viewer.NextAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.PageRequests.Count == 2);
        Assert.True(viewer.IsLoading);

        await viewer.NextAsync(_ct); // a second press while the page is on its way
        Assert.Equal(2, Library.PageRequests.Count);

        Library.PageGate.SetResult();
        await firstPress;

        Assert.False(viewer.IsLoading);
        Assert.Equal(month.Items[2].Id, viewer.Current!.Id); // one step, not two
    }

    [Fact]
    public async Task PageFailsWhileMoving_ShowsAnError_AndStaysOnThePhoto()
    {
        Library.Months.AddRange([new("2026-12", 2), new("2026-11", 2)]);
        var (timeline, viewer) = await StartAsync();
        var december = await OpenAsync(timeline, viewer, "2026-12", 1);
        Library.MonthsThatFail.Add("2026-11");

        await viewer.NextAsync(_ct);

        Assert.NotNull(viewer.Error);
        Assert.Equal(december.Items[1].Id, viewer.Current!.Id);
        Assert.False(viewer.IsLoading);

        Library.MonthsThatFail.Clear(); // pressing again is the "try again"
        await viewer.NextAsync(_ct);

        Assert.Null(viewer.Error);
        Assert.Equal("2026-11-0.jpg", viewer.FileName);
    }

    [Fact]
    public async Task ClosedWhileAPageIsOnItsWay_StaysClosed()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 4));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);
        Library.PageGate = new TaskCompletionSource();
        var pressing = viewer.NextAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.PageRequests.Count == 2);

        viewer.Close(); // closed while the page is on its way
        Library.PageGate.SetResult();
        await pressing;

        Assert.False(viewer.IsOpen); // the page that arrived late did not open the viewer again
        Assert.Null(viewer.Current);
        Assert.False(viewer.IsLoading);
    }

    [Fact]
    public async Task NextAndPreviousPreviews_AreListedForPreloading()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 2);

        Assert.Equal([FakeTimeline.PreviewLink("2026-12", 3), FakeTimeline.PreviewLink("2026-12", 1)], viewer.PreloadUrls);
    }

    [Fact]
    public async Task Preloading_SkipsVideosWithoutPosterAndMissingNeighbours()
    {
        Library.Months.Add(new("2026-12", 4, Videos: 1)); // photo 0 is a video, still Pending
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        Assert.Equal([FakeTimeline.PreviewLink("2026-12", 2)], viewer.PreloadUrls); // the video before it has no preview
    }

    [Fact]
    public async Task NeighbourVideoPoster_IsPreloaded()
    {
        Library.Months.Add(new("2026-12", 4, Videos: 1, VideosWithPoster: 1)); // photo 0 is a video with a poster
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 1);

        Assert.Equal([FakeTimeline.PreviewLink("2026-12", 2), FakeTimeline.PreviewLink("2026-12", 0)], viewer.PreloadUrls);
    }

    // ----- Moving to the trash -----

    [Fact]
    public async Task Delete_ShowsTheNextItem()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        var deleted = month.Items[1].Id;
        var next = month.Items[2].Id;

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Deleted, result);
        Assert.Equal([deleted], Library.MoveRequests); // the server was asked for the shown item, and only for it
        Assert.Equal([deleted], Library.TrashedIds);
        Assert.True(viewer.IsOpen);
        Assert.Equal(next, viewer.Current!.Id); // the older item
        Assert.Equal(4, month.Items.Count); // out of the grid
        Assert.DoesNotContain(month.Items, item => item.Id == deleted);
        Assert.Equal(4, month.Count);
        Assert.False(viewer.IsDeleting);
        Assert.Null(viewer.Error);
    }

    [Fact]
    public async Task Delete_BeforeTheLastItemOfAMonth_NeverLetsThePageReadAnItemThatIsNotThere()
    {
        // Found by visual check 2.6: the page draws again inside "take the item out of the grid", and read the shown item
        // with an index that was one too high (the item after the deleted one had just moved one place up).
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 3);
        var lastOfTheMonth = month.Items[4].Id;
        var drawn = new List<Guid?>();
        timeline.Changed += () =>
        {
            _ = viewer.DateText; // what the viewer's page reads on every draw
            drawn.Add(viewer.Current?.Id);
        };

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Deleted, result);
        Assert.Equal(lastOfTheMonth, viewer.Current!.Id);
        Assert.NotEmpty(drawn);
        Assert.All(drawn, id => Assert.Equal(lastOfTheMonth, id)); // every draw saw the item that is shown, never a wrong one
    }

    [Fact]
    public async Task Delete_OnTheOldestItem_ShowsThePreviousOne()
    {
        Library.Months.Add(new("2026-12", 3));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 2); // the oldest
        var previous = month.Items[1].Id;

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Deleted, result);
        Assert.Equal(previous, viewer.Current!.Id); // the newer one
        Assert.Equal(2, month.Items.Count);
        Assert.False(viewer.CanGoNext); // it is the oldest now
        Assert.True(viewer.CanGoPrevious);
    }

    [Fact]
    public async Task Delete_OfTheOnlyItem_ClosesTheViewer()
    {
        Library.Months.Add(new("2026-12", 1));
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 0);

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.DeletedAndClosed, result);
        Assert.False(viewer.IsOpen);
        Assert.Null(viewer.Current);
        Assert.Empty(timeline.Months); // the month disappeared
        Assert.True(timeline.IsEmpty);
        Assert.False(viewer.IsDeleting);
        Assert.Null(viewer.Error);
    }

    [Fact]
    public async Task Delete_AtTheEndOfAMonth_GoesToTheNextMonth()
    {
        Library.Months.AddRange([new("2026-12", 2), new("2026-11", 2)]);
        var (timeline, viewer) = await StartAsync();
        var december = await OpenAsync(timeline, viewer, "2026-12", 1); // the last item of December

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Deleted, result);
        Assert.Equal("2026-11-0.jpg", viewer.FileName); // the first item of the next (older) month, loaded for it
        Assert.Single(december.Items);
        Assert.Equal(1, december.Count);
        Assert.Equal(["2026-12", "2026-11"], timeline.Months.Select(month => month.Key));
    }

    [Fact]
    public async Task Delete_TheOnlyItemOfAMonth_ShowsTheNextMonth_AndTheMonthDisappears()
    {
        Library.Months.AddRange([new("2026-12", 1), new("2026-11", 2)]);
        var (timeline, viewer) = await StartAsync();
        await OpenAsync(timeline, viewer, "2026-12", 0);

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Deleted, result);
        Assert.Equal(["2026-11"], timeline.Months.Select(month => month.Key));
        Assert.Equal("2026-11-0.jpg", viewer.FileName);
        Assert.False(viewer.CanGoPrevious); // nothing newer is left
    }

    [Fact]
    public async Task Delete_AtTheEndOfALoadedPage_LoadsTheNextPageThenShowsIt()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 4));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1); // the last item of the first page

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Deleted, result);
        Assert.Equal(2, Library.PageRequests.Count); // the next page was asked for, after the deleted item
        Assert.Equal(FakeTimeline.Id("2026-12", 2), viewer.Current!.Id);
        Assert.Equal(3, month.Items.Count); // items 0, 2 and 3

        await viewer.NextAsync(_ct); // the grid and the viewer still agree about where we are

        Assert.Equal(FakeTimeline.Id("2026-12", 3), viewer.Current!.Id);
    }

    [Fact]
    public async Task Delete_RefusedByTheServer_ShowsAnErrorAndKeepsTheItem()
    {
        Library.Months.Add(new("2026-12", 3));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        var shown = month.Items[1].Id;
        Library.TrashRequestsFail = true;

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Failed, result);
        Assert.NotNull(viewer.Error);
        Assert.Equal(shown, viewer.Current!.Id); // still on the same item
        Assert.Equal(3, month.Items.Count); // nothing left the grid
        Assert.Equal(3, month.Count);
        Assert.False(viewer.IsDeleting);

        Library.TrashRequestsFail = false; // pressing again is the "try again"
        result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Deleted, result);
        Assert.Null(viewer.Error);
        Assert.Equal(2, month.Items.Count);
    }

    [Fact]
    public async Task Delete_WhenTheServerIsDown_SaysSo_AndKeepsTheItem()
    {
        Library.Months.Add(new("2026-12", 3));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        _app.Server.IsDown = true;

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Failed, result);
        Assert.Contains("server", viewer.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, month.Items.Count);
    }

    [Fact]
    public async Task Delete_OfAnItemThatIsGoneOnTheServer_StillLeavesTheGrid()
    {
        Library.Months.Add(new("2026-12", 3));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        Library.MakeGone("2026-12", 1); // deleted forever in another tab; the server answers 404

        var result = await viewer.DeleteCurrentAsync(_ct);

        Assert.Equal(DeleteResult.Deleted, result);
        Assert.Equal(2, month.Items.Count);
        Assert.Equal(FakeTimeline.Id("2026-12", 2), viewer.Current!.Id);
    }

    [Fact]
    public async Task Delete_WhileDeleting_IsIgnored()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        Library.MoveGate = new TaskCompletionSource(); // the answer of the server is slow

        var firstPress = viewer.DeleteCurrentAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.MoveRequests.Count == 1);
        Assert.True(viewer.IsDeleting);

        Assert.Equal(DeleteResult.Ignored, await viewer.DeleteCurrentAsync(_ct)); // a second press
        await viewer.NextAsync(_ct); // arrows wait too: the item they would start from is going away
        Assert.Single(Library.MoveRequests);
        Assert.Equal(month.Items[1].Id, viewer.Current!.Id);

        Library.MoveGate.SetResult();
        Assert.Equal(DeleteResult.Deleted, await firstPress);
        Assert.Single(Library.MoveRequests); // one delete, not two
        Assert.Equal(4, month.Items.Count);
    }

    [Fact]
    public async Task Delete_ClosedWhileTheServerWorks_StillTakesTheItemOutOfTheGrid()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        var deleted = month.Items[1].Id;
        Library.MoveGate = new TaskCompletionSource();
        var pressing = viewer.DeleteCurrentAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.MoveRequests.Count == 1);

        viewer.Close(); // the person closes the viewer while the server is answering
        Library.MoveGate.SetResult();
        var result = await pressing;

        Assert.Equal(DeleteResult.Deleted, result); // the page has closed the viewer itself: nothing more to do for it
        Assert.False(viewer.IsOpen); // and it was not opened again
        Assert.DoesNotContain(month.Items, item => item.Id == deleted);
        Assert.Equal(4, month.Count);
    }

    // ----- Closing -----

    [Fact]
    public async Task Close_GivesTheLastPhotoShown()
    {
        Library.Months.Add(new("2026-12", 5));
        var (timeline, viewer) = await StartAsync();
        var month = await OpenAsync(timeline, viewer, "2026-12", 1);
        await viewer.NextAsync(_ct);

        var closedOn = viewer.Close();

        Assert.Equal(month.Items[2].Id, closedOn);
        Assert.False(viewer.IsOpen);
        Assert.Null(viewer.Current);
        Assert.Null(viewer.Close()); // already closed
    }
}
