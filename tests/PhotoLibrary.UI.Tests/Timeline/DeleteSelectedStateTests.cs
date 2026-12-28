using PhotoLibrary.UI.Timeline;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>Task 5.1f: moving the selected photos to the trash together, the question above 50 items, and Undo.</summary>
public sealed class DeleteSelectedStateTests : IDisposable
{
    private const string Dec = "2026-12", Nov = "2026-11", Oct = "2026-10";

    private readonly SelectionTestApp _app = new();

    public void Dispose() => _app.Dispose();

    private DeleteSelectedState Deletion => _app.Deletion;

    // One month of 60 photos, the first `count` of them selected.
    private async Task SelectAsync(int count)
    {
        _app.Library.Months.Add(new(Dec, 60));
        await _app.StartAsync(load: Dec);
        _app.Click(Dec, 0);
        await _app.RangeToAsync(Dec, count - 1);
        Assert.Equal(count, _app.Selection.Count);
    }

    [Fact]
    public async Task Fifty_AreDeletedWithoutAQuestion()
    {
        await SelectAsync(50);

        await _app.DeleteAsync();

        Assert.False(Deletion.IsAsking);
        Assert.Equal(50, _app.Library.TrashedIds.Count);
        Assert.Equal("50 items moved to Trash", Deletion.Message);
    }

    [Fact]
    public async Task FiftyOne_AskFirst()
    {
        await SelectAsync(51);

        await _app.DeleteAsync();
        Assert.True(Deletion.IsAsking);
        Assert.Empty(_app.Library.MoveManyRequests);

        await Deletion.ConfirmAsync(CancellationToken.None);
        Assert.False(Deletion.IsAsking);
        Assert.Equal(51, _app.Library.TrashedIds.Count);
    }

    [Fact]
    public async Task QuestionCancelled_DeletesNothing_AndKeepsTheSelection()
    {
        await SelectAsync(51);
        await _app.DeleteAsync();

        Deletion.CancelQuestion();

        Assert.Empty(_app.Library.MoveManyRequests);
        Assert.Equal(51, _app.Selection.Count);
        Assert.True(_app.Click(Dec, 55)); // and it can be changed again
    }

    [Fact]
    public async Task Delete_SendsOneRequest()
    {
        await SelectAsync(12);

        await _app.DeleteAsync();

        Assert.Equal(12, Assert.Single(_app.Library.MoveManyRequests).Count);
        Assert.Empty(_app.Library.MoveRequests);
    }

    [Fact]
    public async Task Delete_TakesAllOutAtOnce_WithRightCounts()
    {
        _app.Library.PageSize = 4;
        _app.Library.Months.AddRange([new(Dec, 9), new(Nov, 5)]);
        await _app.StartAsync(maxLoadedItems: 6, load: Dec);
        _app.Click(Dec, 0);
        _app.Click(Dec, 2);
        _app.Timeline.SetNear(Dec, false); // December is thrown away, its photos stay selected
        _app.Timeline.SetNear(Nov, true);
        await _app.Timeline.LoadPendingAsync(CancellationToken.None);
        _app.Click(Nov, 1);
        Assert.Empty(_app.Month(Dec).Items);

        await _app.DeleteAsync();

        Assert.Equal(7, _app.Month(Dec).Count);
        Assert.Equal(4, _app.Month(Nov).Count);
        Assert.DoesNotContain(_app.Month(Nov).Items, item => item.Id == SelectionTestApp.Id(Nov, 1));
        Assert.False(_app.Selection.IsOn);
    }

    [Fact]
    public async Task EmptyMonth_Disappears()
    {
        _app.Library.Months.AddRange([new(Dec, 3), new(Nov, 3)]);
        await _app.StartAsync(load: [Dec, Nov]);
        _app.Selection.Toggle();
        await _app.HeaderAsync(Dec);

        await _app.DeleteAsync();

        Assert.Equal([Nov], _app.Timeline.Months.Select(month => month.Key));
    }

    [Fact]
    public async Task DeleteFails_KeepsTheSelection()
    {
        await SelectAsync(3);
        _app.Library.TrashRequestsFail = true;

        await _app.DeleteAsync();

        Assert.Equal(60, _app.Month(Dec).Count);
        Assert.Equal(3, _app.Selection.Count);
        Assert.Equal(DeleteSelectedState.DeleteFailedText, _app.Selection.Note);
        Assert.Null(Deletion.Message);

        _app.Library.TrashRequestsFail = false;
        await _app.DeleteAsync(); // pressed again
        Assert.Equal(57, _app.Month(Dec).Count);
    }

    [Fact]
    public async Task ServerOff_KeepsTheSelection()
    {
        await SelectAsync(3);
        _app.App.Server.IsDown = true;

        await _app.DeleteAsync();

        Assert.Equal(3, _app.Selection.Count);
        Assert.Equal(DeleteSelectedState.DeleteFailedText, _app.Selection.Note);
    }

    [Fact]
    public async Task DoublePress_DeletesOnce()
    {
        await SelectAsync(3);
        _app.Library.MoveGate = new TaskCompletionSource();

        var first = _app.DeleteAsync();
        await TestApp.WaitUntilAsync(() => _app.Library.MoveManyRequests.Count == 1);
        await _app.DeleteAsync();
        Assert.False(_app.Click(Dec, 20)); // the selection cannot change now
        _app.Selection.Cancel();
        Assert.Equal(3, _app.Selection.Count);
        _app.Library.MoveGate.SetResult();
        await first;

        Assert.Single(_app.Library.MoveManyRequests);
        Assert.Equal("3 items moved to Trash", Deletion.Message);
    }

    [Fact]
    public async Task PhotoGoneOnAnotherDevice_LeavesTheGridWithoutAnError()
    {
        await SelectAsync(3);
        _app.Library.MakeGone(Dec, 1);

        await _app.DeleteAsync();

        Assert.Equal(57, _app.Month(Dec).Count);
        Assert.Equal("2 items moved to Trash", Deletion.Message);
        await _app.UndoAsync();
        Assert.Equal(2, Assert.Single(_app.Library.RestoreManyRequests).Count); // only what really went to the trash
    }

    [Fact]
    public async Task Undo_BringsThemBack_InTheRightPlace()
    {
        _app.Library.PageSize = 4;
        _app.Library.Months.AddRange([new(Dec, 10), new(Nov, 3)]);
        await _app.StartAsync(load: [Dec, Nov]);
        _app.Click(Dec, 1);
        _app.Click(Dec, 2);
        await _app.DeleteAsync();
        Assert.Equal(8, _app.Month(Dec).Count);

        await _app.UndoAsync();

        Assert.Equal(10, _app.Month(Dec).Count);
        Assert.Equal(
            Enumerable.Range(0, 4).Select(i => SelectionTestApp.Id(Dec, i)),
            _app.Month(Dec).Items.Take(4).Select(item => item.Id));
        Assert.Equal("2 items are back.", Deletion.Message);
        Assert.Equal(UndoOffer.None, Deletion.Offer);

        // The rest of the month loads as always, and nobody is there twice.
        await _app.Timeline.LoadUntilAsync(_app.Month(Dec), int.MaxValue, CancellationToken.None);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => SelectionTestApp.Id(Dec, i)), _app.Month(Dec).Items.Select(item => item.Id));
    }

    [Fact]
    public async Task Undo_BringsBackAMonthThatWasGone()
    {
        _app.Library.Months.AddRange([new(Dec, 2), new(Nov, 3), new(Oct, 2)]);
        await _app.StartAsync(load: [Dec, Nov, Oct]);
        _app.Selection.Toggle();
        await _app.HeaderAsync(Nov);
        await _app.DeleteAsync();
        Assert.Equal([Dec, Oct], _app.Timeline.Months.Select(month => month.Key));

        await _app.UndoAsync();

        Assert.Equal([Dec, Nov, Oct], _app.Timeline.Months.Select(month => month.Key));
        _app.Timeline.SetNear(Nov, true);
        await _app.Timeline.LoadPendingAsync(CancellationToken.None);
        Assert.Equal(3, _app.Month(Nov).Items.Count);
        Assert.Equal(2, _app.Month(Dec).Items.Count); // the other months were left alone
    }

    [Fact]
    public async Task Undo_SaysHowManyCameBack()
    {
        await SelectAsync(12);
        await _app.DeleteAsync();
        _app.Library.RestoreConflicts[SelectionTestApp.Id(Dec, 3)] = "gone";
        _app.Library.RestoreConflicts[SelectionTestApp.Id(Dec, 4)] = "gone";

        await _app.UndoAsync();

        Assert.Equal("10 of 12 items are back. 2 could not be restored.", Deletion.Message);
        Assert.Equal(58, _app.Month(Dec).Count);
    }

    [Fact]
    public async Task UndoFails_SaysWhereThePhotosAre()
    {
        await SelectAsync(12);
        await _app.DeleteAsync();
        _app.App.Server.IsDown = true;

        await _app.UndoAsync();

        Assert.Equal("Undo did not work. The items are in the Trash for 30 days.", Deletion.Message);
        Assert.Equal(UndoOffer.TryAgain, Deletion.Offer);
        Assert.Equal(48, _app.Month(Dec).Count);

        _app.App.Server.IsDown = false;
        await _app.UndoAsync();
        Assert.Equal("12 items are back.", Deletion.Message);
        Assert.Equal(60, _app.Month(Dec).Count);
    }

    [Fact]
    public async Task Undo_WhenTheMonthsCannotBeAsked_StillHasRightCounts()
    {
        _app.Library.Months.AddRange([new(Dec, 2), new(Nov, 5)]);
        await _app.StartAsync(load: [Dec, Nov]);
        _app.Selection.Toggle();
        await _app.HeaderAsync(Dec);
        _app.Click(Nov, 1);
        await _app.DeleteAsync();
        _app.Library.ActionGate = new TaskCompletionSource();

        var undo = _app.UndoAsync();
        await TestApp.WaitUntilAsync(() => _app.Library.RestoreManyRequests.Count == 1);
        _app.Library.BucketsFail = true;
        _app.Library.MonthsThatFail.Add(Nov);
        _app.Library.ActionGate.SetResult();
        await undo;

        Assert.Equal([(Dec, 2), (Nov, 5)], _app.Timeline.Months.Select(month => (month.Key, month.Count)));
    }

    [Fact]
    public async Task UndoDoublePress_AsksOnce()
    {
        await SelectAsync(3);
        await _app.DeleteAsync();
        _app.Library.ActionGate = new TaskCompletionSource();

        var first = _app.UndoAsync();
        await TestApp.WaitUntilAsync(() => _app.Library.RestoreManyRequests.Count == 1);
        await _app.UndoAsync();
        _app.Library.ActionGate.SetResult();
        await first;

        Assert.Single(_app.Library.RestoreManyRequests);
    }

    [Fact]
    public async Task SecondDelete_ReplacesTheMessage()
    {
        await SelectAsync(3);
        await _app.DeleteAsync();
        _app.App.Clock.Advance(TimeSpan.FromSeconds(9));

        _app.Click(Dec, 10);
        await _app.DeleteAsync();
        Assert.Equal("1 item moved to Trash", Deletion.Message);
        _app.App.Clock.Advance(TimeSpan.FromSeconds(9)); // the time of the first message does not close the second one
        Assert.NotNull(Deletion.Message);

        await _app.UndoAsync();
        Assert.Equal([SelectionTestApp.Id(Dec, 10)], Assert.Single(_app.Library.RestoreManyRequests));
    }

    [Fact]
    public async Task Message_GoesAwayAfterTenSeconds()
    {
        await SelectAsync(3);
        await _app.DeleteAsync();

        _app.App.Clock.Advance(TimeSpan.FromSeconds(9.9));
        Assert.NotNull(Deletion.Message);
        _app.App.Clock.Advance(TimeSpan.FromSeconds(0.2));

        Assert.Null(Deletion.Message);
        await _app.UndoAsync(); // too late: nothing happens
        Assert.Empty(_app.Library.RestoreManyRequests);
    }

    [Fact]
    public async Task Message_StaysWhileTheMouseIsOnIt()
    {
        await SelectAsync(3);
        await _app.DeleteAsync();
        _app.App.Clock.Advance(TimeSpan.FromSeconds(6));

        Deletion.Hold(true);
        _app.App.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.NotNull(Deletion.Message);

        Deletion.Hold(false); // 4 seconds were left
        _app.App.Clock.Advance(TimeSpan.FromSeconds(3.9));
        Assert.NotNull(Deletion.Message);
        _app.App.Clock.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Null(Deletion.Message);
    }

    [Fact]
    public async Task PageOnItsWay_DoesNotBringDeletedOnesBack()
    {
        _app.Library.PageSize = 4;
        _app.Library.Months.AddRange([new(Dec, 8), new(Nov, 4)]);
        await _app.StartAsync(maxLoadedItems: 8, load: Dec);
        _app.Selection.Toggle();
        await _app.HeaderAsync(Dec); // all 8 are selected
        _app.Click(Dec, 0);
        _app.Timeline.SetNear(Dec, false);
        _app.Timeline.SetNear(Nov, true);
        await _app.Timeline.LoadPendingAsync(CancellationToken.None);
        Assert.Empty(_app.Month(Dec).Items); // thrown away, and now asked for again
        _app.Library.PageRequests.Clear();
        _app.Timeline.SetNear(Dec, true);
        _app.Library.PageGate = new TaskCompletionSource();
        var loading = _app.Timeline.LoadPendingAsync(CancellationToken.None);
        await TestApp.WaitUntilAsync(() => _app.Library.PageRequests.Count == 1); // the page still has photos 0 to 3

        await _app.DeleteAsync();
        _app.Library.PageGate.SetResult();
        await loading;

        Assert.Equal([SelectionTestApp.Id(Dec, 0)], _app.Month(Dec).Items.Select(item => item.Id));
        Assert.Equal(1, _app.Month(Dec).Count);
    }

    [Fact]
    public async Task PageLeftWhileDeleting_StillDeletes_AndTouchesNothingAfter()
    {
        await SelectAsync(3);
        _app.Library.MoveGate = new TaskCompletionSource();
        using var pageClosed = new CancellationTokenSource();

        var delete = Deletion.DeleteAsync(pageClosed.Token);
        await TestApp.WaitUntilAsync(() => _app.Library.MoveManyRequests.Count == 1);
        await pageClosed.CancelAsync();
        _app.Library.MoveGate.SetResult();
        await delete;

        Assert.Equal(3, _app.Library.TrashedIds.Count);
        Assert.Null(Deletion.Message);
    }

    [Fact]
    public async Task Grid_NotesThePlaceBefore_AndPutsItBackAfter()
    {
        await SelectAsync(3);
        var steps = new List<string>();
        Deletion.BeforeGridChanges = ids =>
        {
            steps.Add($"before {ids.Count}, {_app.Month(Dec).Count} in the grid");
            return Task.CompletedTask;
        };
        Deletion.AfterGridChanged = () => steps.Add($"after, {_app.Month(Dec).Count} in the grid");

        await _app.DeleteAsync();
        await _app.UndoAsync();

        Assert.Equal(["before 3, 60 in the grid", "after, 57 in the grid", "before 0, 57 in the grid", "after, 60 in the grid"], steps);
    }
}
