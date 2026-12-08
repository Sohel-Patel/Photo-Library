using System.Globalization;
using PhotoLibrary.UI.Timeline;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>The rules of the photo grid: which months load, when, and what is thrown away. Against the pretend server.</summary>
public sealed class TimelineStateTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly CancellationToken _ct = CancellationToken.None;

    public void Dispose() => _app.Dispose();

    private FakeTimeline Library => _app.Server.Timeline;

    // Logs in and makes a state. maxLoadedItems is small in the tests that look at throwing months away.
    private async Task<TimelineState> StartAsync(int maxLoadedItems = TimelineState.DefaultMaxLoadedItems)
    {
        await _app.LoginAsync();
        var state = new TimelineState(new TimelineClient(_app.Api), maxLoadedItems);
        await state.LoadMonthsAsync(_ct);
        return state;
    }

    private static MonthState Month(TimelineState state, string key) => state.Months.Single(month => month.Key == key);

    // ----- The list of months -----

    [Fact]
    public async Task Months_AreNewestFirst_WithLabelAndCount()
    {
        Library.Months.AddRange([new("2026-12", 5), new("2026-03", 3), new("2025-01", 2)]);

        var state = await StartAsync();

        Assert.Equal(["2026-12", "2026-03", "2025-01"], state.Months.Select(month => month.Key));
        Assert.Equal(["December 2026", "March 2026", "January 2025"], state.Months.Select(month => month.Label));
        Assert.Equal([5, 3, 2], state.Months.Select(month => month.Count));
        Assert.True(state.MonthsLoaded);
        Assert.Null(state.LoadError);
    }

    [Fact]
    public void MonthLabel_IsEnglishMonthAndYear()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // a German computer must still see English

            Assert.Equal("December 2026", MonthState.LabelFor("2026-12"));
            Assert.Equal("not a month", MonthState.LabelFor("not a month"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public async Task CountText_UsesSingularForOne()
    {
        Library.Months.AddRange([new("2026-12", 1), new("2026-11", 52)]);

        var state = await StartAsync();

        Assert.Equal("1 item", Month(state, "2026-12").CountText);
        Assert.Equal("52 items", Month(state, "2026-11").CountText);
    }

    [Fact]
    public async Task EmptyLibrary_IsReportedAsEmpty()
    {
        var state = await StartAsync();

        Assert.True(state.IsEmpty);
        Assert.Empty(state.Months);
        Assert.Null(state.LoadError);
    }

    // ----- Loading photos only for months that are near -----

    [Fact]
    public async Task NothingIsLoaded_UntilAMonthIsNear()
    {
        Library.Months.AddRange([new("2026-12", 5), new("2026-11", 5)]);
        var state = await StartAsync();

        await state.LoadPendingAsync(_ct);

        Assert.Empty(Library.PageRequests);
        Assert.Equal(0, state.LoadedItemCount);
    }

    [Fact]
    public async Task NearMonth_LoadsItsFirstPage()
    {
        Library.PageSize = 2;
        Library.Months.AddRange([new("2026-12", 5), new("2026-11", 5)]);
        var state = await StartAsync();

        state.SetNear("2026-11", true);
        await state.LoadPendingAsync(_ct);

        Assert.Equal([("2026-11", (string?)null)], Library.PageRequests); // only that month, no cursor
        var month = Month(state, "2026-11");
        Assert.Equal(2, month.Items.Count);
        Assert.False(month.IsComplete);
        Assert.NotNull(month.NextCursor);
        Assert.Empty(Month(state, "2026-12").Items);
    }

    [Fact]
    public async Task RestOfMonthNear_LoadsTheNextPageWithTheCursor()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 5));
        var state = await StartAsync();
        state.SetNear("2026-12", true);
        await state.LoadPendingAsync(_ct);
        var cursorOfFirstPage = Month(state, "2026-12").NextCursor;

        await state.LoadPendingAsync(_ct); // the end of the loaded part is not near yet: nothing happens
        Assert.Single(Library.PageRequests);

        state.SetRestNear("2026-12", true);
        await state.LoadPendingAsync(_ct);

        Assert.Equal(2, Library.PageRequests.Count);
        Assert.Equal(cursorOfFirstPage, Library.PageRequests[1].Cursor);
        Assert.Equal(4, Month(state, "2026-12").Items.Count);
    }

    [Fact]
    public async Task AfterAPage_TheRestIsNotNearUntilTheBrowserSaysSo()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 9));
        var state = await StartAsync();
        state.SetNear("2026-12", true);
        await state.LoadPendingAsync(_ct);
        state.SetRestNear("2026-12", true);

        await state.LoadPendingAsync(_ct); // page 2 arrives; the rest block moved down, so it is not near any more

        Assert.Equal(2, Library.PageRequests.Count); // not 5 pages in a row
        Assert.Equal(4, Month(state, "2026-12").Items.Count);
        Assert.False(Month(state, "2026-12").IsRestNear);
    }

    [Fact]
    public async Task LastPage_CompletesTheMonthAndFixesItsCount()
    {
        Library.PageSize = 3;
        Library.Months.Add(new("2026-12", Count: 5, ReportedCount: 9)); // the list said 9, but now there are 5
        var state = await StartAsync();
        var month = Month(state, "2026-12");
        Assert.Equal(9, month.Count);

        state.SetNear("2026-12", true);
        await state.LoadPendingAsync(_ct); // first page: 3 of 5
        state.SetRestNear("2026-12", true);
        await state.LoadPendingAsync(_ct); // second and last page

        Assert.True(month.IsComplete);
        Assert.Equal(5, month.Items.Count);
        Assert.Equal(5, month.Count);
        Assert.Equal(2, Library.PageRequests.Count);

        await state.LoadPendingAsync(_ct); // complete: nothing more to ask for
        Assert.Equal(2, Library.PageRequests.Count);
    }

    [Fact]
    public async Task MonthNoLongerNear_IsNotLoaded()
    {
        Library.Months.AddRange([new("2026-12", 5), new("2026-11", 5)]);
        var state = await StartAsync();

        state.SetNear("2026-12", true);
        state.SetNear("2026-11", true);
        state.SetNear("2026-12", false); // scrolled past it before anything was loaded
        await state.LoadPendingAsync(_ct);

        Assert.Equal([("2026-11", (string?)null)], Library.PageRequests);
    }

    [Fact]
    public async Task OnlyOnePageIsLoadedAtATime()
    {
        Library.Months.AddRange([new("2026-12", 5), new("2026-11", 5), new("2026-10", 5)]);
        var state = await StartAsync();
        foreach (var month in state.Months)
        {
            state.SetNear(month.Key, true);
        }

        await Task.WhenAll(state.LoadPendingAsync(_ct), state.LoadPendingAsync(_ct)); // two callers at the same moment

        Assert.Equal(1, Library.MostRequestsAtOnce);
        Assert.Equal(3, Library.PageRequests.Count);
        Assert.Equal(["2026-12", "2026-11", "2026-10"], Library.PageRequests.Select(request => request.Month)); // newest first
        Assert.All(state.Months, month => Assert.True(month.IsLoaded));
    }

    // ----- The viewer shares the loader with the grid -----

    [Fact]
    public async Task PinnedMonth_IsNeverDropped()
    {
        Library.Months.AddRange([new("2026-12", 3), new("2026-11", 3)]);
        var state = await StartAsync(maxLoadedItems: 3);
        state.SetNear("2026-12", true);
        await state.LoadPendingAsync(_ct);
        state.SetNear("2026-12", false); // December is far from the screen now
        state.Pin("2026-12"); // but the viewer is showing one of its photos

        state.SetNear("2026-11", true);
        await state.LoadPendingAsync(_ct); // 6 items are loaded, the limit is 3

        Assert.Equal(3, Month(state, "2026-12").Items.Count);

        state.Unpin("2026-12"); // the viewer is closed: December is far and may go

        Assert.Empty(Month(state, "2026-12").Items);
        Assert.Equal(3, Month(state, "2026-11").Items.Count);
    }

    [Fact]
    public async Task GridAndViewer_NeverAskForTwoPagesAtTheSameTime()
    {
        Library.PageSize = 2;
        Library.Months.AddRange([new("2026-12", 4), new("2026-11", 4)]);
        var state = await StartAsync();
        Library.PageGate = new TaskCompletionSource(); // pages hang on the way until the test lets them go
        state.SetNear("2026-11", true);
        var gridLoading = state.LoadPendingAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.PageRequests.Count == 1);

        var viewerLoading = state.LoadUntilAsync(Month(state, "2026-12"), 0, _ct); // the viewer wants a page too
        await Task.Delay(100);
        Assert.Single(Library.PageRequests); // it waits for the page that is on its way

        Library.PageGate.SetResult();
        await Task.WhenAll(gridLoading, viewerLoading);

        Assert.Equal(1, Library.MostRequestsAtOnce);
        Assert.True(await viewerLoading);
        Assert.True(Month(state, "2026-12").IsLoaded);
        Assert.True(Month(state, "2026-11").IsLoaded);
    }

    // ----- Keeping the page small -----

    [Fact]
    public async Task TooManyItems_FarMonthsAreDroppedFirst()
    {
        Library.Months.AddRange([new("2026-12", 3), new("2026-11", 3), new("2026-10", 3), new("2026-09", 3)]);
        var state = await StartAsync(maxLoadedItems: 6);

        await ScrollToAsync(state, "2026-12");
        await ScrollToAsync(state, "2026-11");
        Assert.Equal(6, state.LoadedItemCount); // exactly the limit: nothing is thrown away yet

        await ScrollToAsync(state, "2026-10"); // 9 items now: the one farthest from October (December) goes

        Assert.Empty(Month(state, "2026-12").Items);
        Assert.Equal(3, Month(state, "2026-11").Items.Count);
        Assert.Equal(3, Month(state, "2026-10").Items.Count);
        Assert.Equal(3, Month(state, "2026-12").Count); // it keeps its count, so its place in the page stays the same
    }

    [Fact]
    public async Task NearMonths_AreNeverDropped()
    {
        Library.Months.AddRange([new("2026-12", 3), new("2026-11", 3)]);
        var state = await StartAsync(maxLoadedItems: 3);

        state.SetNear("2026-12", true);
        state.SetNear("2026-11", true);
        await state.LoadPendingAsync(_ct);

        Assert.Equal(6, state.LoadedItemCount); // over the limit, but both are on the screen
        Assert.Equal(3, Month(state, "2026-12").Items.Count);
        Assert.Equal(3, Month(state, "2026-11").Items.Count);
    }

    [Fact]
    public async Task DroppedMonth_LoadsAgainWhenNear()
    {
        Library.Months.AddRange([new("2026-12", 3), new("2026-11", 3), new("2026-10", 3)]);
        var state = await StartAsync(maxLoadedItems: 3);
        await ScrollToAsync(state, "2026-12");
        await ScrollToAsync(state, "2026-10"); // December is thrown away
        Assert.Empty(Month(state, "2026-12").Items);

        await ScrollToAsync(state, "2026-12"); // back up

        Assert.Equal(3, Month(state, "2026-12").Items.Count);
        Assert.Equal(2, Library.PageRequests.Count(request => request.Month == "2026-12")); // asked again from the start
        Assert.Null(Library.PageRequests.Last(request => request.Month == "2026-12").Cursor);
    }

    [Fact]
    public async Task PageThatArrivesAfterTheMonthWasDropped_IsIgnored()
    {
        Library.PageSize = 3;
        Library.Months.Add(new("2026-12", 9));
        var state = await StartAsync(maxLoadedItems: 2);
        var month = Month(state, "2026-12");
        state.SetNear("2026-12", true);
        await state.LoadPendingAsync(_ct); // first page: 3 items, over the limit but near

        Library.PageGate = new TaskCompletionSource(); // the next page will hang on the way
        state.SetRestNear("2026-12", true);
        var loading = state.LoadPendingAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.PageRequests.Count == 2);

        state.SetNear("2026-12", false); // scrolled far away: the month is thrown away while the page is on its way
        state.SetRestNear("2026-12", false);
        Assert.Empty(month.Items);
        Library.PageGate.SetResult();
        await loading;

        Assert.Empty(month.Items); // the page that arrived late was not added to the empty month
        Assert.False(month.IsLoaded);
    }

    // ----- Errors -----

    [Fact]
    public async Task BucketsFail_ShowsError_TryAgainWorks()
    {
        Library.Months.Add(new("2026-12", 5));
        await _app.LoginAsync();
        var state = new TimelineState(new TimelineClient(_app.Api));

        _app.Server.IsDown = true;
        await state.LoadMonthsAsync(_ct);

        Assert.NotNull(state.LoadError);
        Assert.False(state.MonthsLoaded);
        Assert.False(state.IsEmpty); // "cannot load" is not the same as "no photos"

        _app.Server.IsDown = false;
        await state.LoadMonthsAsync(_ct); // "Try again"

        Assert.Null(state.LoadError);
        Assert.Single(state.Months);
    }

    [Fact]
    public async Task PageFails_ShowsErrorInThatMonth_TryAgainWorks()
    {
        Library.Months.AddRange([new("2026-12", 5), new("2026-11", 5)]);
        Library.MonthsThatFail.Add("2026-12");
        var state = await StartAsync();
        state.SetNear("2026-12", true);
        state.SetNear("2026-11", true);

        await state.LoadPendingAsync(_ct);

        Assert.NotNull(Month(state, "2026-12").Error);
        Assert.Empty(Month(state, "2026-12").Items);
        Assert.Equal(5, Month(state, "2026-11").Items.Count); // the other month was not blocked by it
        Assert.Equal(1, Library.PageRequests.Count(request => request.Month == "2026-12")); // no asking again and again

        await state.LoadPendingAsync(_ct); // still near, still an error: it waits for "Try again"
        Assert.Equal(1, Library.PageRequests.Count(request => request.Month == "2026-12"));

        Library.MonthsThatFail.Clear();
        await state.RetryMonthAsync("2026-12", _ct);

        Assert.Null(Month(state, "2026-12").Error);
        Assert.Equal(5, Month(state, "2026-12").Items.Count);
    }

    // ----- The server is back (task 3.4): what failed is tried again by itself -----

    [Fact]
    public async Task RetryFailed_LoadsTheListOfMonthsAgain()
    {
        Library.Months.Add(new("2026-12", 5));
        await _app.LoginAsync();
        var state = new TimelineState(new TimelineClient(_app.Api));
        _app.Server.IsDown = true;
        await state.LoadMonthsAsync(_ct);
        Assert.NotNull(state.LoadError);

        _app.Server.IsDown = false;
        await state.RetryFailedAsync(_ct);

        Assert.Null(state.LoadError);
        Assert.True(state.MonthsLoaded);
        Assert.Single(state.Months);
    }

    [Fact]
    public async Task RetryFailed_LoadsEveryFailedMonthThatIsNearTheScreen()
    {
        Library.Months.AddRange([new("2026-12", 5), new("2026-11", 5), new("2026-10", 5)]);
        Library.MonthsThatFail.Add("2026-12");
        Library.MonthsThatFail.Add("2026-11");
        var state = await StartAsync();
        state.SetNear("2026-12", true);
        state.SetNear("2026-11", true);
        await state.LoadPendingAsync(_ct);
        state.SetNear("2026-11", false); // the person scrolled on: this month is not near any more
        var changes = 0;
        state.Changed += () => changes++;
        Library.MonthsThatFail.Clear();

        await state.RetryFailedAsync(_ct);

        Assert.Null(Month(state, "2026-12").Error);
        Assert.Equal(5, Month(state, "2026-12").Items.Count); // near: loaded
        Assert.Null(Month(state, "2026-11").Error); // not near: ready, loads when it comes near
        Assert.Empty(Month(state, "2026-11").Items);
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task RetryFailed_WhenStillOff_KeepsTheErrors_AndTriesAgainNextTime()
    {
        Library.Months.Add(new("2026-12", 5));
        Library.MonthsThatFail.Add("2026-12");
        var state = await StartAsync();
        state.SetNear("2026-12", true);
        await state.LoadPendingAsync(_ct);

        await state.RetryFailedAsync(_ct); // the server still fails
        Assert.NotNull(Month(state, "2026-12").Error);

        Library.MonthsThatFail.Clear();
        await state.RetryFailedAsync(_ct);

        Assert.Null(Month(state, "2026-12").Error);
        Assert.Equal(5, Month(state, "2026-12").Items.Count);
    }

    [Fact]
    public async Task RetryFailed_WhenNothingFailed_AsksTheServerNothing()
    {
        Library.Months.Add(new("2026-12", 5));
        var state = await StartAsync();
        state.SetNear("2026-12", true);
        await state.LoadPendingAsync(_ct);
        _app.Server.Log.Clear();

        await state.RetryFailedAsync(_ct);

        Assert.Empty(_app.Server.Log);
        Assert.Equal(5, Month(state, "2026-12").Items.Count);
    }

    // ----- Moving an item to the trash -----

    [Fact]
    public async Task Remove_TakesTheItemOutAndLowersTheCount()
    {
        Library.Months.AddRange([new("2026-12", 5), new("2026-11", 3)]);
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12");
        var december = Month(state, "2026-12");
        var removed = december.Items[2].Id;
        var versionBefore = december.Version;
        var changes = 0;
        state.Changed += () => changes++;

        var done = state.Remove(removed);

        Assert.True(done);
        Assert.Equal(4, december.Items.Count);
        Assert.DoesNotContain(december.Items, item => item.Id == removed);
        Assert.Equal(4, december.Count);
        Assert.Equal("4 items", december.CountText);
        Assert.Equal(3, Month(state, "2026-11").Count); // other months are not touched
        Assert.True(december.Version > versionBefore); // the month is drawn again
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task Remove_LastItemOfAMonth_RemovesTheMonth()
    {
        Library.Months.AddRange([new("2026-12", 1), new("2026-11", 3)]);
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12");

        state.Remove(Month(state, "2026-12").Items[0].Id);

        Assert.Equal(["2026-11"], state.Months.Select(month => month.Key));
        Assert.False(state.IsEmpty);
    }

    [Fact]
    public async Task Remove_LastItemOfTheLibrary_MakesTheLibraryEmpty()
    {
        Library.Months.Add(new("2026-12", 1));
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12");

        state.Remove(Month(state, "2026-12").Items[0].Id);

        Assert.Empty(state.Months);
        Assert.True(state.IsEmpty);
    }

    [Fact]
    public async Task Remove_AnItemThatIsNotLoaded_ChangesNothing()
    {
        Library.Months.Add(new("2026-12", 5));
        var state = await StartAsync(); // nothing loaded yet

        var done = state.Remove(FakeTimeline.Id("2026-12", 2));

        Assert.False(done);
        Assert.Equal(5, Month(state, "2026-12").Count);
    }

    [Fact]
    public async Task Remove_FromAMonthLoadedInPages_KeepsLoadingTheRest()
    {
        Library.PageSize = 3;
        Library.Months.Add(new("2026-12", 7));
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12"); // first page: items 0 to 2
        var december = Month(state, "2026-12");
        var removed = december.Items[2].Id; // the LAST item of the page: the next page starts after it

        Library.PutInTrash("2026-12", 2); // the server has it in the trash too
        state.Remove(removed);
        Assert.Equal(6, december.Count); // not complete yet: the count is the server's count minus one

        state.SetRestNear("2026-12", true);
        await state.LoadPendingAsync(_ct); // items 3 to 5
        state.SetRestNear("2026-12", true);
        await state.LoadPendingAsync(_ct); // item 6, the end

        Assert.True(december.IsComplete);
        Assert.Equal(6, december.Items.Count);
        Assert.Equal(6, december.Count);
        Assert.Equal([0, 1, 3, 4, 5, 6], december.Items.Select(item => int.Parse(item.OriginalFileName.Split('-')[2].Split('.')[0])));
    }

    [Fact]
    public async Task Remove_WhileAPageIsOnItsWay_TheItemDoesNotComeBack()
    {
        Library.PageSize = 2;
        Library.Months.Add(new("2026-12", 6));
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12"); // items 0 and 1
        var december = Month(state, "2026-12");

        // The second page (items 2 and 3) is asked for, and the server makes it ...
        Library.PageGate = new TaskCompletionSource();
        state.SetRestNear("2026-12", true);
        var loading = state.LoadPendingAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.PageRequests.Count == 2);

        // ... then item 2 is moved to the trash, and the page arrives with it anyway.
        Library.PutInTrash("2026-12", 2);
        state.Remove(FakeTimeline.Id("2026-12", 2));
        Library.PageGate.SetResult();
        await loading;

        Assert.DoesNotContain(december.Items, item => item.Id == FakeTimeline.Id("2026-12", 2));
        Assert.Equal(3, december.Items.Count); // 0, 1 and 3
    }

    // ----- What each cell looks like -----

    [Fact]
    public async Task ReadyPhoto_UsesTheSmallLink()
    {
        Library.Months.Add(new("2026-12", 3, Videos: 1, Pending: 1));
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12");

        var ready = Month(state, "2026-12").Items[2];

        Assert.Equal(AssetCellKind.Thumbnail, AssetCells.KindOf(ready));
        Assert.Equal(FakeTimeline.SmallLink("2026-12", 2), ready.Urls.Small);
    }

    [Fact]
    public async Task Video_GetsThePlayPlaceholder()
    {
        Library.Months.Add(new("2026-12", 3, Videos: 1, Pending: 1));
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12");

        Assert.Equal(AssetCellKind.Video, AssetCells.KindOf(Month(state, "2026-12").Items[0]));
    }

    [Fact]
    public async Task VideoWithPoster_IsAPictureCellWithAPlayBadge()
    {
        Library.Months.Add(new("2026-12", 3, Videos: 2, VideosWithPoster: 1));
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12");

        var video = Month(state, "2026-12").Items[0];

        Assert.Equal(AssetCellKind.VideoWithPoster, AssetCells.KindOf(video)); // the page draws the picture and the badge for this kind
        Assert.Equal(FakeTimeline.SmallLink("2026-12", 0), video.Urls.Small);
    }

    [Fact]
    public async Task VideoWithoutPoster_IsAGreyCell()
    {
        Library.Months.Add(new("2026-12", 3, Videos: 2, VideosWithPoster: 1));
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12");

        Assert.Equal(AssetCellKind.Video, AssetCells.KindOf(Month(state, "2026-12").Items[1]));
    }

    [Fact]
    public void FailedVideo_IsAGreyCell()
    {
        var taken = new DateTime(2026, 12, 1, 12, 0, 0);
        var failed = new PhotoLibrary.Contracts.Assets.AssetSummary(
            Guid.NewGuid(), "Video", "video/mp4", "broken.mp4", SizeBytes: 1000, Width: null, Height: null, DurationSeconds: null,
            taken, taken, ThumbStatus: "Failed", IsFavorite: false, new PhotoLibrary.Contracts.Assets.AssetUrls(null, null, "/api/v1/files/x/original?sig=fake"));

        Assert.Equal(AssetCellKind.Video, AssetCells.KindOf(failed));
    }

    [Fact]
    public async Task CellLabel_SaysPhotoOrVideoAndTheDate()
    {
        Library.Months.Add(new("2026-12", 5, Videos: 1)); // photo 0 is a video; the pretend library starts on 1 December 2026
        var state = await StartAsync();
        state.SetNear("2026-12", true);
        await state.LoadPendingAsync(_ct);

        var items = Month(state, "2026-12").Items;
        Assert.Equal("Video, 1 December 2026", AssetCells.LabelFor(items[0]));
        Assert.Equal("Photo, 1 December 2026", AssetCells.LabelFor(items[1]));
    }

    [Fact]
    public async Task PendingPhoto_GetsAGreyPlaceholder()
    {
        Library.Months.Add(new("2026-12", 3, Videos: 1, Pending: 1));
        var state = await StartAsync();
        await ScrollToAsync(state, "2026-12");

        var pending = Month(state, "2026-12").Items[1];

        Assert.Equal(AssetCellKind.NoThumbnail, AssetCells.KindOf(pending));
        Assert.Null(pending.Urls.Small);
    }

    // The person scrolls so that only this month is near, and the first page of it arrives.
    private async Task ScrollToAsync(TimelineState state, string month)
    {
        foreach (var other in state.Months.Where(m => m.Key != month))
        {
            state.SetNear(other.Key, false);
            state.SetRestNear(other.Key, false);
        }

        state.SetNear(month, true);
        await state.LoadPendingAsync(_ct);
    }
}
