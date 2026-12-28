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
    public async Task LongPress_OnASelectedPhoto_KeepsItSelected()
    {
        await StartAsync();
        _app.Click(Dec, 2);

        Assert.True(Press(Dec, 2));

        Assert.Equal([2], _app.SelectedIn(Dec));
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
