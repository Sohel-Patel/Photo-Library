using PhotoLibrary.UI.Connect;
using PhotoLibrary.UI.Timeline;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>Task 5.1g: the long press and the drag on the phone, in the rules (<see cref="SelectionState"/>). A page has 200 photos in the pretend server.</summary>
public sealed class DragSelectTests : IDisposable
{
    private const string Dec = "2025-12", Nov = "2025-11", Oct = "2025-10";

    private readonly SelectionTestApp _app = new();

    public void Dispose() => _app.Dispose();

    private Task StartAsync(int dec = 5, int nov = 5, int oct = 5, int limit = 1000, params string[] load)
    {
        _app.Library.Months.AddRange([new(Dec, dec), new(Nov, nov), new(Oct, oct)]);
        _app.Library.MaxAssetsPerChange = limit;
        return _app.StartAsync(load: load.Length > 0 ? load : [Dec, Nov, Oct]);
    }

    private bool Press(string month, int index) => _app.Selection.StartDrag(SelectionTestApp.Id(month, index));

    private void DragTo(string month, int index) => _app.Selection.DragTo(SelectionTestApp.Id(month, index));

    [Fact]
    public async Task LongPress_SelectsThePhoto_AndStartsSelectionMode()
    {
        await StartAsync();

        Assert.True(Press(Dec, 2));
        _app.Selection.EndDrag();

        Assert.True(_app.Selection.IsOn);
        Assert.Equal([2], _app.SelectedIn(Dec));
    }

    [Fact]
    public async Task LongPress_OnASelectedPhoto_TakesItOut()
    {
        // Since the owner's change after task 5.1 (like Google Photos): the photo where the drag starts decides the mode.
        await StartAsync();
        _app.Click(Dec, 1);
        _app.Click(Dec, 2);

        Assert.True(Press(Dec, 2));

        Assert.True(_app.Selection.IsDeselecting);
        Assert.Equal([1], _app.SelectedIn(Dec));
    }

    // ---- the drag that starts on a selected photo takes the range out (the owner's change after task 5.1) ----

    [Fact]
    public async Task SecondDrag_StartingOnASelectedPhoto_Deselects()
    {
        await StartAsync();
        Press(Dec, 0);
        DragTo(Nov, 2); // first drag: Dec 0-4 and Nov 0-2 = 8
        _app.Selection.EndDrag();
        Assert.Equal(8, _app.Selection.Count);

        Assert.True(Press(Dec, 3)); // second drag, on a selected photo
        DragTo(Nov, 0);
        _app.Selection.EndDrag();

        Assert.Equal([0, 1, 2], _app.SelectedIn(Dec)); // before the range: as it was
        Assert.Equal([1, 2], _app.SelectedIn(Nov)); // after the range: as it was
        Assert.Equal(5, _app.Selection.Count); // the count went down
        Assert.True(_app.Selection.IsOn);
    }

    [Fact]
    public async Task SecondDrag_StartingOnAnUnselectedPhoto_Selects()
    {
        await StartAsync();
        Press(Dec, 0);
        DragTo(Dec, 1);
        _app.Selection.EndDrag();

        Assert.True(Press(Dec, 3)); // not selected: this drag selects
        DragTo(Nov, 1);
        _app.Selection.EndDrag();

        Assert.False(_app.Selection.IsDeselecting);
        Assert.Equal([0, 1, 3, 4], _app.SelectedIn(Dec)); // 2 was not in either range
        Assert.Equal([0, 1], _app.SelectedIn(Nov));
        Assert.Equal(6, _app.Selection.Count);
    }

    [Fact]
    public async Task DeselectingDrag_OnlyTakesOutWhatWasSelected_AndPhotosOutsideStay()
    {
        await StartAsync();
        _app.Click(Dec, 1);
        _app.Click(Dec, 3);
        _app.Click(Nov, 4);

        Press(Dec, 1);
        DragTo(Nov, 0); // the range Dec 1 .. Nov 0 holds Dec 2 and Dec 4, which were never selected
        _app.Selection.EndDrag();

        Assert.Empty(_app.SelectedIn(Dec)); // nothing in the range is selected now (and nothing new is)
        Assert.Equal([4], _app.SelectedIn(Nov)); // outside the range
        Assert.Equal(1, _app.Selection.Count);
    }

    [Fact]
    public async Task DeselectingDrag_BackAndForthInOneDrag_GivesBackWhatTheFingerLeaves()
    {
        await StartAsync();
        Press(Dec, 0);
        DragTo(Nov, 4); // all 10 of December and November
        _app.Selection.EndDrag();

        Press(Dec, 2);
        DragTo(Nov, 1);
        Assert.Equal([0, 1], _app.SelectedIn(Dec));
        Assert.Equal([2, 3, 4], _app.SelectedIn(Nov));

        DragTo(Dec, 3); // back: Dec 4 and Nov 0-1 come back
        Assert.Equal([0, 1, 4], _app.SelectedIn(Dec));
        Assert.Equal([0, 1, 2, 3, 4], _app.SelectedIn(Nov));

        DragTo(Dec, 0); // to the other side of the first photo
        Assert.Equal([3, 4], _app.SelectedIn(Dec));
        Assert.Equal(7, _app.Selection.Count);

        DragTo(Nov, 0); // and over to the far side again
        _app.Selection.EndDrag();
        Assert.Equal([0, 1], _app.SelectedIn(Dec));
        Assert.Equal([1, 2, 3, 4], _app.SelectedIn(Nov));
        Assert.Equal(6, _app.Selection.Count);
    }

    [Fact]
    public async Task DeselectingDrag_PaintsOnlyTheChanges()
    {
        await StartAsync();
        Press(Dec, 0);
        DragTo(Dec, 4);
        _app.Selection.EndDrag();
        Press(Dec, 0);
        DragTo(Dec, 2);
        _app.Painted.Clear();

        DragTo(Dec, 3); // one more out
        DragTo(Dec, 1); // two back

        Assert.Equal(2, _app.Painted.Count);
        Assert.Equal([SelectionTestApp.Id(Dec, 3)], _app.Painted[0].Removed);
        Assert.Empty(_app.Painted[0].Added);
        Assert.Equal([SelectionTestApp.Id(Dec, 2), SelectionTestApp.Id(Dec, 3)], _app.Painted[1].Added.Order());
        Assert.Empty(_app.Painted[1].Removed);
    }

    [Fact]
    public async Task DeselectingTheLastPhoto_EndsSelectionMode_WhenTheFingerGoesUp()
    {
        await StartAsync();
        Press(Dec, 1);
        DragTo(Dec, 3);
        _app.Selection.EndDrag();

        Press(Dec, 3);
        DragTo(Dec, 1);
        Assert.Equal(0, _app.Selection.Count);
        Assert.True(_app.Selection.IsOn); // the finger is still down: it may go back

        _app.Selection.EndDrag();
        Assert.False(_app.Selection.IsOn);
        Assert.False(_app.Painted[^1].On);
    }

    [Fact]
    public async Task DeselectingDrag_GoingBackBeforeTheFingerIsUp_KeepsSelectionMode()
    {
        await StartAsync();
        Press(Dec, 1);
        DragTo(Dec, 2);
        _app.Selection.EndDrag();

        Press(Dec, 1);
        DragTo(Dec, 2); // all out
        DragTo(Dec, 1); // Dec 2 comes back
        _app.Selection.EndDrag();

        Assert.True(_app.Selection.IsOn);
        Assert.Equal([2], _app.SelectedIn(Dec));
    }

    [Fact]
    public async Task DeselectingDrag_WithTheEdgeScroll_GoesOnIntoPhotosThatLoadDuringTheDrag()
    {
        // The page scrolls by itself at the edge (dragselect.js) and loads the next part. The finger's drag stops where photos are not loaded yet,
        // goes on into them when they come, and keeps its months loaded until the finger is up, the same as a selecting drag.
        await StartAsync(dec: 250); // December's first page has 200
        Press(Dec, 150);
        DragTo(Dec, 199);
        _app.Selection.EndDrag(); // Dec 150-199 selected (50)
        await _app.Timeline.LoadUntilAsync(_app.Month(Dec), 249, CancellationToken.None);
        _app.Selection.Click(SelectionTestApp.Id(Dec, 230));
        _app.Selection.Click(SelectionTestApp.Id(Nov, 1));
        Assert.Equal(52, _app.Selection.Count);

        Press(Dec, 160); // a selected photo: this drag takes out
        DragTo(Nov, 2); // the finger at the bottom edge, everything in between is loaded now
        Assert.Equal([150, 151, 152, 153, 154, 155, 156, 157, 158, 159], _app.SelectedIn(Dec));
        Assert.Empty(_app.SelectedIn(Nov));

        _app.Timeline.SetNear(Dec, false); // scrolled far away from December meanwhile
        await _app.Timeline.LoadUntilAsync(_app.Month(Oct), 4, CancellationToken.None);
        Assert.Equal(250, _app.Month(Dec).Items.Count); // the drag keeps its month loaded

        DragTo(Dec, 200); // the page scrolls back up with the finger: what it leaves comes back
        _app.Selection.EndDrag();
        Assert.Equal([.. Enumerable.Range(150, 10), 230], _app.SelectedIn(Dec)); // 160-199 out; 230 came back
        Assert.Equal([1], _app.SelectedIn(Nov)); // came back
        Assert.Equal(12, _app.Selection.Count);
    }

    [Fact]
    public async Task Drag_GrowsAndShrinksTheRange()
    {
        await StartAsync();
        Press(Dec, 3);

        DragTo(Nov, 1);
        Assert.Equal([3, 4], _app.SelectedIn(Dec));
        Assert.Equal([0, 1], _app.SelectedIn(Nov));

        DragTo(Dec, 4);
        Assert.Equal([3, 4], _app.SelectedIn(Dec));
        Assert.Empty(_app.SelectedIn(Nov));

        DragTo(Dec, 1); // to the other side of the first photo
        Assert.Equal([1, 2, 3], _app.SelectedIn(Dec));
        Assert.Equal(3, _app.Selection.Count);
    }

    [Fact]
    public async Task Drag_KeepsWhatWasSelectedBefore()
    {
        await StartAsync();
        _app.Click(Dec, 0);
        _app.Click(Dec, 3);
        Press(Dec, 2);

        DragTo(Dec, 4);
        Assert.Equal([0, 2, 3, 4], _app.SelectedIn(Dec));

        DragTo(Dec, 2); // back: 3 was selected before the drag
        Assert.Equal([0, 2, 3], _app.SelectedIn(Dec));
        Assert.Equal(3, _app.Selection.Count);
    }

    [Fact]
    public async Task Drag_AnswersOnlyWithTheChanges()
    {
        await StartAsync();
        Press(Dec, 0);
        DragTo(Dec, 2);
        _app.Painted.Clear();

        DragTo(Dec, 3);
        DragTo(Dec, 3); // the same photo again: nothing to paint

        var change = Assert.Single(_app.Painted);
        Assert.Equal([SelectionTestApp.Id(Dec, 3)], change.Added);
        Assert.Empty(change.Removed);
    }

    [Fact]
    public async Task Drag_StopsAtThePartThatIsNotLoaded()
    {
        await StartAsync(dec: 250); // the first page has 200
        Press(Dec, 198);

        DragTo(Nov, 2);

        Assert.Equal([198, 199], _app.SelectedIn(Dec));
        Assert.Empty(_app.SelectedIn(Nov)); // the 50 in between were not seen
    }

    [Fact]
    public async Task DragUpwards_StopsAtThePartThatIsNotLoaded()
    {
        await StartAsync(dec: 250);
        Press(Nov, 1);

        DragTo(Dec, 100);

        Assert.Equal([0, 1], _app.SelectedIn(Nov));
        Assert.Empty(_app.SelectedIn(Dec));
    }

    [Fact]
    public async Task Drag_StopsAtAMonthThatIsNotLoaded()
    {
        await StartAsync(load: [Dec, Oct]);
        Press(Dec, 4);

        DragTo(Oct, 0);

        Assert.Equal([4], _app.SelectedIn(Dec));
        Assert.Empty(_app.SelectedIn(Oct));
    }

    [Fact]
    public async Task Drag_StopsGrowingAtTheLimit_AndSaysWhy()
    {
        await StartAsync(limit: 3);
        Press(Dec, 0);

        DragTo(Nov, 0);
        Assert.Equal([0, 1, 2], _app.SelectedIn(Dec));
        Assert.Equal("You can select up to 3 items at a time.", _app.Selection.Note);

        DragTo(Dec, 1);
        Assert.Equal(2, _app.Selection.Count);
        Assert.Null(_app.Selection.Note);
    }

    [Fact]
    public async Task LongPress_AtTheLimit_SelectsNothing()
    {
        await StartAsync(limit: 2);
        _app.Click(Dec, 0);
        _app.Click(Dec, 1);

        Assert.False(Press(Dec, 3));

        Assert.Equal(2, _app.Selection.Count);
        Assert.False(_app.Selection.IsDragging);
    }

    [Fact]
    public async Task MonthsOfTheDrag_StayLoaded_UntilTheFingerGoesUp()
    {
        await StartAsync(dec: 150, nov: 1500, oct: 1500);
        await _app.Timeline.LoadUntilAsync(_app.Month(Nov), 1499, CancellationToken.None);
        Press(Dec, 0);
        DragTo(Nov, 600);
        _app.Timeline.SetNear(Dec, false); // far above the screen now
        await _app.Timeline.LoadUntilAsync(_app.Month(Oct), 1499, CancellationToken.None); // more than the grid keeps

        Assert.Equal(150, _app.Month(Dec).Items.Count);
        DragTo(Nov, 100);
        Assert.Equal(251, _app.Selection.Count);

        _app.Selection.EndDrag();
        Assert.Empty(_app.Month(Dec).Items); // thrown away now
        Assert.Equal(251, _app.Selection.Count); // but still selected
    }

    [Fact]
    public async Task AfterTheFingerIsUp_TheRangeStays_AndMovesDoNothing()
    {
        await StartAsync();
        Press(Dec, 0);
        DragTo(Dec, 2);
        Assert.False(_app.Click(Dec, 4)); // no taps while a finger drags
        _app.Selection.EndDrag();

        DragTo(Dec, 4);
        Assert.Equal([0, 1, 2], _app.SelectedIn(Dec));
        Assert.True(_app.Click(Dec, 4));
        Assert.Equal(4, _app.Selection.Count);
    }

    [Fact]
    public async Task BackDuringADrag_ForgetsEverything()
    {
        await StartAsync();
        Press(Dec, 0);
        DragTo(Dec, 2);

        _app.Selection.Cancel();
        DragTo(Dec, 4); // the finger is still on the screen

        Assert.False(_app.Selection.IsOn);
        Assert.Equal(0, _app.Selection.Count);
        Assert.False(_app.Selection.IsDragging);
    }

    [Fact]
    public async Task ServerOffDuringADrag_KeepsTheRange()
    {
        await StartAsync(load: [Dec]);
        Press(Dec, 0);
        DragTo(Dec, 2);
        _app.App.Server.IsDown = true;

        _app.Timeline.SetNear(Nov, true);
        await _app.Timeline.LoadPendingAsync(CancellationToken.None); // November does not come
        DragTo(Dec, 4);
        _app.Selection.EndDrag();

        Assert.NotNull(_app.Month(Nov).Error);
        Assert.Equal([0, 1, 2, 3, 4], _app.SelectedIn(Dec));
    }

    [Fact]
    public async Task ServerWithoutTheNewRequest_HasNoLongPress()
    {
        _app.Library.Months.Add(new(Dec, 5));
        _app.Library.MaxAssetsPerChange = null;
        await _app.StartAsync(load: [Dec]);

        Assert.False(Press(Dec, 0));
        Assert.False(_app.Selection.IsOn);
    }
}
