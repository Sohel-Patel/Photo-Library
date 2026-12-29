using PhotoLibrary.UI.Timeline;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>Task 5.1e: the rules of selecting many photos (which photos are selected after a click, Shift+click, a month header, Cancel).</summary>
public sealed class SelectionStateTests : IDisposable
{
    private const string Dec = "2026-12", Nov = "2026-11", Oct = "2026-10";

    private readonly SelectionTestApp _app = new();

    public void Dispose() => _app.Dispose();

    private SelectionState Selection => _app.Selection;

    [Fact]
    public async Task FirstCheck_StartsSelectionMode()
    {
        _app.Library.Months.Add(new(Dec, 5));
        await _app.StartAsync(load: Dec);
        Assert.False(Selection.IsOn);

        Assert.True(_app.Click(Dec, 2));

        Assert.True(Selection.IsOn);
        Assert.Equal([2], _app.SelectedIn(Dec));
        Assert.Equal("1 selected", Selection.CountText);
    }

    [Fact]
    public async Task TapAddsAndRemoves()
    {
        _app.Library.Months.Add(new(Dec, 5));
        await _app.StartAsync(load: Dec);

        _app.Click(Dec, 0);
        _app.Click(Dec, 3);
        _app.Click(Dec, 0);

        Assert.Equal([3], _app.SelectedIn(Dec));
        Assert.Equal(1, Selection.Count);
    }

    [Fact]
    public async Task LastOneRemoved_EndsSelectionMode()
    {
        _app.Library.Months.Add(new(Dec, 5));
        await _app.StartAsync(load: Dec);

        _app.Click(Dec, 0);
        _app.Click(Dec, 0);

        Assert.False(Selection.IsOn);
        Assert.False(_app.Painted[^1].On);
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(4, 1)]
    public async Task Range_WorksInBothDirections(int first, int second)
    {
        _app.Library.Months.Add(new(Dec, 6));
        await _app.StartAsync(load: Dec);

        _app.Click(Dec, first);
        await _app.RangeToAsync(Dec, second);

        Assert.Equal([1, 2, 3, 4], _app.SelectedIn(Dec));
    }

    [Fact]
    public async Task Range_StartsAgainAtTheLastClickedPhoto()
    {
        _app.Library.Months.Add(new(Dec, 9));
        await _app.StartAsync(load: Dec);

        _app.Click(Dec, 1);
        await _app.RangeToAsync(Dec, 3);
        await _app.RangeToAsync(Dec, 5);

        Assert.Equal([1, 2, 3, 4, 5], _app.SelectedIn(Dec));
    }

    [Fact]
    public async Task Range_WithNoPhotoBefore_SelectsOnlyThisOne()
    {
        _app.Library.Months.Add(new(Dec, 5));
        await _app.StartAsync(load: Dec);

        await _app.RangeToAsync(Dec, 3);

        Assert.Equal([3], _app.SelectedIn(Dec));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Range_GoesOverMonths(bool downwards)
    {
        _app.Library.Months.AddRange([new(Dec, 4), new(Nov, 3), new(Oct, 4)]);
        await _app.StartAsync(load: [Dec, Nov, Oct]);

        _app.Click(downwards ? Dec : Oct, downwards ? 2 : 1);
        await _app.RangeToAsync(downwards ? Oct : Dec, downwards ? 1 : 2);

        Assert.Equal([2, 3], _app.SelectedIn(Dec));
        Assert.Equal([0, 1, 2], _app.SelectedIn(Nov));
        Assert.Equal([0, 1], _app.SelectedIn(Oct));
        Assert.Equal(7, Selection.Count);
    }

    [Fact]
    public async Task Range_LoadsMissingPages()
    {
        _app.Library.PageSize = 3;
        _app.Library.Months.AddRange([new(Dec, 8), new(Nov, 7), new(Oct, 8)]);
        await _app.StartAsync(load: [Dec, Oct]); // only 3 of December, nothing of November, 3 of October

        _app.Click(Dec, 1);
        await _app.RangeToAsync(Oct, 2);

        Assert.Equal(Enumerable.Range(1, 7), _app.SelectedIn(Dec));
        Assert.Equal(Enumerable.Range(0, 7), _app.SelectedIn(Nov));
        Assert.Equal([0, 1, 2], _app.SelectedIn(Oct));
        Assert.DoesNotContain((Oct, "after-2"), _app.Library.PageRequests); // the rest of the last month is not needed
        Assert.False(Selection.IsLoading);
    }

    [Fact]
    public async Task Range_CanBeStopped()
    {
        _app.Library.Months.AddRange([new(Dec, 3), new(Nov, 3), new(Oct, 3)]);
        await _app.StartAsync(load: [Dec, Oct]);
        _app.Click(Dec, 0);
        _app.Library.PageGate = new TaskCompletionSource(); // November does not arrive

        var range = _app.RangeToAsync(Oct, 2);
        await TestApp.WaitUntilAsync(() => _app.Library.PageRequests.Any(request => request.Month == Nov));
        Assert.True(Selection.IsLoading);
        Assert.False(_app.Click(Dec, 1)); // other clicks wait
        Selection.Escape();
        await range;

        Assert.False(Selection.IsLoading);
        Assert.True(Selection.IsOn); // the first Esc stops the loading, the next one ends the mode
        Assert.Equal(1, Selection.Count);
        Assert.Null(Selection.Note);
        Selection.Escape();
        Assert.False(Selection.IsOn);
    }

    [Fact]
    public async Task CancelWhileARangeLoads_NeverBringsTheSelectionBack()
    {
        _app.Library.Months.AddRange([new(Dec, 3), new(Nov, 3), new(Oct, 3)]);
        await _app.StartAsync(load: [Dec, Oct]);
        _app.Click(Dec, 0);
        _app.Library.PageGate = new TaskCompletionSource();

        var range = _app.RangeToAsync(Oct, 2);
        await TestApp.WaitUntilAsync(() => _app.Library.PageRequests.Any(request => request.Month == Nov));
        Selection.Cancel();
        _app.Library.PageGate.SetResult();
        await range;

        Assert.False(Selection.IsOn);
        Assert.Equal(0, Selection.Count);
    }

    [Fact]
    public async Task Range_WhenAPageDoesNotCome_AddsNothing_AndSaysSo()
    {
        _app.Library.Months.AddRange([new(Dec, 3), new(Nov, 3), new(Oct, 3)]);
        await _app.StartAsync(load: [Dec, Oct]);
        _app.Click(Dec, 0);
        _app.Library.MonthsThatFail.Add(Nov);

        await _app.RangeToAsync(Oct, 2);

        Assert.Equal(1, Selection.Count);
        Assert.Equal(SelectionState.LoadFailedText, Selection.Note);
    }

    [Fact]
    public async Task Limit_StopsTheSelection()
    {
        _app.Library.MaxAssetsPerChange = 3;
        _app.Library.Months.Add(new(Dec, 9));
        await _app.StartAsync(load: Dec);
        _app.Click(Dec, 0);
        _app.Click(Dec, 1);
        _app.Click(Dec, 2);
        Assert.Null(Selection.Note);

        Assert.False(_app.Click(Dec, 3));

        Assert.Equal(3, Selection.Count);
        Assert.Equal("You can select up to 3 items at a time.", Selection.Note);

        await _app.RangeToAsync(Dec, 6);
        Assert.Equal(3, Selection.Count); // a range over the limit adds nothing at all

        _app.Click(Dec, 0); // taking one out always works, and the sentence goes away
        Assert.Equal(2, Selection.Count);
        Assert.Null(Selection.Note);
    }

    // ---- Shift+click on a selected photo takes the range out (the owner's change after task 5.1, the same rule as the finger's drag) ----

    [Fact]
    public async Task ShiftClickOnASelectedPhoto_DeselectsTheRange()
    {
        _app.Library.Months.Add(new(Dec, 9));
        await _app.StartAsync(load: Dec);
        _app.Click(Dec, 1);
        await _app.RangeToAsync(Dec, 7); // 1-7 selected

        _app.Click(Dec, 2); // a plain click still toggles one photo: 2 out, and the range starts there
        _app.Click(Dec, 2); // 2 back in
        await _app.RangeToAsync(Dec, 5); // 5 is selected: 2-5 go out

        Assert.Equal([1, 6, 7], _app.SelectedIn(Dec));
        Assert.Equal(3, Selection.Count);
    }

    [Fact]
    public async Task ShiftClickOnAnUnselectedPhoto_StillSelectsTheRange()
    {
        _app.Library.Months.Add(new(Dec, 9));
        await _app.StartAsync(load: Dec);
        _app.Click(Dec, 1);
        _app.Click(Dec, 4);

        await _app.RangeToAsync(Dec, 6); // 6 is not selected: 4-6 are added

        Assert.Equal([1, 4, 5, 6], _app.SelectedIn(Dec));
    }

    [Fact]
    public async Task ShiftClickDeselecting_GoesOverMonths_AndIsNotStoppedByTheLimit()
    {
        _app.Library.MaxAssetsPerChange = 10;
        _app.Library.Months.AddRange([new(Dec, 4), new(Nov, 50), new(Oct, 4)]);
        await _app.StartAsync(load: [Dec, Oct]);
        _app.Click(Dec, 1);
        _app.Click(Dec, 3);
        _app.Click(Oct, 0);
        _app.Click(Oct, 2);
        _app.Click(Dec, 2); // the last clicked photo: the range starts here

        await _app.RangeToAsync(Oct, 0); // a selected photo: Dec 2 .. Oct 0 go out, although 50 photos lie in between

        Assert.Equal([1], _app.SelectedIn(Dec));
        Assert.Equal([2], _app.SelectedIn(Oct));
        Assert.Null(Selection.Note);
    }

    [Fact]
    public async Task ShiftClickDeselectingTheLastPhotos_EndsSelectionMode()
    {
        _app.Library.Months.Add(new(Dec, 5));
        await _app.StartAsync(load: Dec);
        _app.Click(Dec, 1);
        await _app.RangeToAsync(Dec, 3);

        await _app.RangeToAsync(Dec, 1); // from 3 back to 1, all selected: all out

        Assert.Equal(0, Selection.Count);
        Assert.False(Selection.IsOn);
    }

    [Fact]
    public async Task RangeOverTheLimit_LoadsNothing()
    {
        _app.Library.MaxAssetsPerChange = 10;
        _app.Library.Months.AddRange([new(Dec, 2), new(Nov, 50), new(Oct, 2)]);
        await _app.StartAsync(load: [Dec, Oct]);
        _app.Click(Dec, 0);

        await _app.RangeToAsync(Oct, 1);

        Assert.Equal(1, Selection.Count);
        Assert.Equal(Selection.LimitText, Selection.Note);
        Assert.DoesNotContain(_app.Library.PageRequests, request => request.Month == Nov);
    }

    [Fact]
    public async Task Month_SelectsAll_ThenNone()
    {
        _app.Library.Months.AddRange([new(Dec, 4), new(Nov, 2)]);
        await _app.StartAsync(load: [Dec, Nov]);
        _app.Click(Nov, 0);
        _app.Click(Dec, 1);
        Assert.Equal(MonthSelection.Some, Selection.SelectionOf(_app.Month(Dec)));

        await _app.HeaderAsync(Dec);
        Assert.Equal(MonthSelection.All, Selection.SelectionOf(_app.Month(Dec)));
        Assert.Equal(5, Selection.Count);

        await _app.HeaderAsync(Dec);
        Assert.Equal(MonthSelection.None, Selection.SelectionOf(_app.Month(Dec)));
        Assert.Equal(1, Selection.Count);
        Assert.True(Selection.IsOn);
    }

    [Fact]
    public async Task MonthHeader_OutsideSelectionMode_DoesNothing()
    {
        _app.Library.Months.Add(new(Dec, 4));
        await _app.StartAsync(load: Dec);

        await _app.HeaderAsync(Dec);

        Assert.False(Selection.IsOn);
        Assert.Empty(_app.Painted);
    }

    [Fact]
    public async Task MonthNotFullyLoaded_LoadsTheRestFirst()
    {
        _app.Library.PageSize = 3;
        _app.Library.Months.Add(new(Dec, 8));
        await _app.StartAsync(load: Dec);
        Selection.Toggle();

        await _app.HeaderAsync(Dec);

        Assert.Equal(8, Selection.Count);
        Assert.Equal(3, _app.Library.PageRequests.Count);
    }

    [Fact]
    public async Task MonthOverTheLimit_SelectsNothing_AndSaysWhy()
    {
        _app.Library.MaxAssetsPerChange = 5;
        _app.Library.Months.AddRange([new(Dec, 2), new(Nov, 4)]);
        await _app.StartAsync(load: [Dec, Nov]);
        _app.Click(Dec, 0);
        _app.Click(Dec, 1);

        await _app.HeaderAsync(Nov);

        Assert.Equal(2, Selection.Count);
        Assert.Equal("You can select up to 5 items at a time.", Selection.Note);
    }

    [Fact]
    public async Task SelectButton_StartsWithNothingSelected()
    {
        _app.Library.Months.Add(new(Dec, 4));
        await _app.StartAsync(load: Dec);

        Selection.Toggle();

        Assert.True(Selection.IsOn);
        Assert.Equal(0, Selection.Count);
        Assert.Equal("0 selected", Selection.CountText);
        Selection.Toggle();
        Assert.False(Selection.IsOn);
    }

    [Fact]
    public async Task DroppedMonth_KeepsItsSelection()
    {
        _app.Library.Months.AddRange([new(Dec, 5), new(Nov, 5), new(Oct, 5)]);
        await _app.StartAsync(maxLoadedItems: 6, load: Dec);
        _app.Click(Dec, 1);

        _app.Timeline.SetNear(Dec, false); // the person scrolls away: December is thrown away
        _app.Timeline.SetNear(Oct, true);
        await _app.Timeline.LoadPendingAsync(CancellationToken.None);
        Assert.Empty(_app.Month(Dec).Items);

        Assert.True(Selection.IsSelected(SelectionTestApp.Id(Dec, 1)));
        await _app.RangeToAsync(Oct, 0); // the range starts at the photo that is not loaded any more
        Assert.Equal([1, 2, 3, 4], _app.SelectedIn(Dec));
        Assert.Equal(5 + 5, Selection.Count);
    }

    [Fact]
    public async Task Answers_HaveOnlyTheChanges()
    {
        _app.Library.Months.Add(new(Dec, 6));
        await _app.StartAsync(load: Dec);

        _app.Click(Dec, 1);
        await _app.RangeToAsync(Dec, 3);
        _app.Click(Dec, 2);

        Assert.Equal([SelectionTestApp.Id(Dec, 1)], _app.Painted[0].Added);
        Assert.Equal([SelectionTestApp.Id(Dec, 2), SelectionTestApp.Id(Dec, 3)], _app.Painted[1].Added); // photo 1 was selected already
        Assert.Empty(_app.Painted[2].Added);
        Assert.Equal([SelectionTestApp.Id(Dec, 2)], _app.Painted[2].Removed);
    }

    [Fact]
    public async Task Cancel_ForgetsEverything()
    {
        _app.Library.Months.Add(new(Dec, 6));
        await _app.StartAsync(load: Dec);
        _app.Click(Dec, 1);
        await _app.RangeToAsync(Dec, 3);

        Selection.Cancel();

        Assert.False(Selection.IsOn);
        Assert.Equal(0, Selection.Count);
        Assert.Equal(3, _app.Painted[^1].Removed.Count);

        await _app.RangeToAsync(Dec, 5); // the old photo is not the start of a new range
        Assert.Equal([5], _app.SelectedIn(Dec));
    }

    [Fact]
    public async Task ServerWithoutTheNewRequest_OffersNoSelection()
    {
        _app.Library.MaxAssetsPerChange = null;
        _app.Library.Months.Add(new(Dec, 6));
        await _app.StartAsync(load: Dec);

        Assert.False(Selection.IsOffered);
        Assert.False(_app.Click(Dec, 1));
        Selection.Toggle();
        Assert.False(Selection.IsOn);
    }

    [Fact]
    public async Task UnknownPhoto_IsNeverSelected()
    {
        _app.Library.Months.Add(new(Dec, 6));
        await _app.StartAsync(load: Dec);

        Assert.False(Selection.Click(Guid.NewGuid()));

        Assert.False(Selection.IsOn);
    }
}
