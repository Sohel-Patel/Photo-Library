using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Tests.Trash;

/// <summary>The rules of the Trash page: the list, restore, delete forever, empty trash, and errors. Against the pretend server.</summary>
public sealed class TrashStateTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly CancellationToken _ct = CancellationToken.None;

    public void Dispose() => _app.Dispose();

    private FakeTimeline Library => _app.Server.Timeline;

    private async Task<TrashState> StartAsync()
    {
        await _app.LoginAsync();
        return new TrashState(new TrashClient(_app.Api));
    }

    // ----- The list -----

    [Fact]
    public async Task Load_ShowsItemsAndCount()
    {
        Library.Months.Add(new("2026-12", 5));
        var first = Library.PutInTrash("2026-12", 1);
        var second = Library.PutInTrash("2026-12", 3); // moved to the trash later: shown first
        var state = await StartAsync();

        await state.LoadAsync(_ct);

        Assert.True(state.IsLoaded);
        Assert.False(state.IsEmpty);
        Assert.Equal([second, first], state.Items.Select(item => item.Asset.Id));
        Assert.Equal(2, state.TotalCount);
        Assert.Equal(30, state.TrashDays);
        Assert.Equal(29, state.Items[0].DaysLeft);
        Assert.False(state.HasMore);
        Assert.Null(state.LoadError);
    }

    [Fact]
    public async Task Load_EmptyTrash_IsEmpty()
    {
        Library.Months.Add(new("2026-12", 5));
        var state = await StartAsync();

        await state.LoadAsync(_ct);

        Assert.True(state.IsEmpty);
        Assert.Empty(state.Items);
        Assert.Equal(0, state.TotalCount);
    }

    [Fact]
    public async Task EmptyTrash_IsNotShownAsEmptyBeforeItHasLoaded()
    {
        var state = await StartAsync();

        Assert.False(state.IsEmpty); // "not loaded yet" is not the same as "empty"
    }

    [Fact]
    public async Task ShowMore_LoadsTheNextPage()
    {
        Library.Months.Add(new("2026-12", 8));
        Library.TrashPageSize = 2;
        for (var i = 0; i < 5; i++)
        {
            Library.PutInTrash("2026-12", i);
        }

        var state = await StartAsync();

        await state.LoadAsync(_ct);
        Assert.Equal(2, state.Items.Count);
        Assert.True(state.HasMore);
        Assert.Equal(5, state.TotalCount);

        await state.ShowMoreAsync(_ct);
        Assert.Equal(4, state.Items.Count);
        Assert.True(state.HasMore);

        await state.ShowMoreAsync(_ct);
        Assert.Equal(5, state.Items.Count);
        Assert.False(state.HasMore);

        Assert.Equal(Library.TrashedIds, state.Items.Select(item => item.Asset.Id)); // same order as the server, none twice
        Assert.Equal(3, Library.TrashPageRequests.Count);
        Assert.Null(Library.TrashPageRequests[0]); // the first page has no cursor
        Assert.NotNull(Library.TrashPageRequests[1]); // the next ones send the cursor of the page before
    }

    [Fact]
    public async Task ShowMore_WithNothingMore_AsksNothing()
    {
        Library.Months.Add(new("2026-12", 3));
        Library.PutInTrash("2026-12", 0);
        var state = await StartAsync();
        await state.LoadAsync(_ct);

        await state.ShowMoreAsync(_ct);

        Assert.Single(Library.TrashPageRequests);
    }

    // ----- Restore -----

    [Fact]
    public async Task Restore_RemovesTheItemFromTheList()
    {
        Library.Months.Add(new("2026-12", 5));
        var keep = Library.PutInTrash("2026-12", 1);
        var restored = Library.PutInTrash("2026-12", 3);
        var state = await StartAsync();
        await state.LoadAsync(_ct);

        await state.RestoreAsync(restored, _ct);

        Assert.Equal([restored], Library.RestoreRequests);
        Assert.Equal([keep], state.Items.Select(item => item.Asset.Id));
        Assert.Equal(1, state.TotalCount);
        Assert.Equal([keep], Library.TrashedIds); // the server has it back in the timeline
        Assert.Null(state.ActionError);
        Assert.False(state.IsBusy(restored));
    }

    [Fact]
    public async Task Restore_PutsThePhotoBackInTheTimeline()
    {
        Library.Months.AddRange([new("2026-12", 1), new("2026-11", 2)]);
        var photo = Library.PutInTrash("2026-12", 0);
        var state = await StartAsync();
        await state.LoadAsync(_ct);
        var timeline = new TimelineState(new TimelineClient(_app.Api));
        await timeline.LoadMonthsAsync(_ct);
        Assert.Equal(["2026-11"], timeline.Months.Select(month => month.Key)); // December has only the trashed photo

        await state.RestoreAsync(photo, _ct);
        await timeline.LoadMonthsAsync(_ct);

        Assert.Equal(["2026-12", "2026-11"], timeline.Months.Select(month => month.Key));
        Assert.Equal(1, timeline.Months[0].Count);
    }

    [Fact]
    public async Task Restore_RefusedWithAReason_ShowsItAndLoadsTheListAgain()
    {
        Library.Months.Add(new("2026-12", 5));
        var stuck = Library.PutInTrash("2026-12", 1);
        Library.RestoreConflicts[stuck] = "The file of this item is gone, so it cannot be restored.";
        var state = await StartAsync();
        await state.LoadAsync(_ct);

        await state.RestoreAsync(stuck, _ct);

        Assert.Equal("The file of this item is gone, so it cannot be restored.", state.ActionError);
        Assert.Equal(2, Library.TrashPageRequests.Count); // the list was loaded again: the server's list is the truth
        Assert.Single(state.Items); // it can still be deleted forever
        Assert.False(state.IsBusy(stuck));
    }

    [Fact]
    public async Task Restore_OfAnItemDeletedForeverMeanwhile_RemovesItQuietly()
    {
        Library.Months.Add(new("2026-12", 5));
        var gone = Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        await state.LoadAsync(_ct);
        Library.MakeGone("2026-12", 1); // the 30 days ended, or another tab deleted it; the server answers 404

        await state.RestoreAsync(gone, _ct);

        Assert.Empty(state.Items);
        Assert.Null(state.ActionError); // nothing to tell: the item is gone, as the person wanted it not to be in the trash
    }

    // ----- Delete forever -----

    [Fact]
    public async Task DeleteForever_RemovesTheItemFromTheList()
    {
        Library.Months.Add(new("2026-12", 5));
        var keep = Library.PutInTrash("2026-12", 1);
        var deleted = Library.PutInTrash("2026-12", 3);
        var state = await StartAsync();
        await state.LoadAsync(_ct);

        await state.DeleteForeverAsync(deleted, _ct);

        Assert.Equal([deleted], Library.DeleteForeverRequests);
        Assert.Equal([keep], state.Items.Select(item => item.Asset.Id));
        Assert.Equal(1, state.TotalCount);
        Assert.Contains(deleted, Library.GoneIds);
        Assert.Null(state.ActionError);
    }

    [Fact]
    public async Task DeleteForever_Refused_KeepsTheItemAndShowsAMessage()
    {
        Library.Months.Add(new("2026-12", 5));
        var item = Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        await state.LoadAsync(_ct);
        Library.TrashRequestsFail = true;

        await state.DeleteForeverAsync(item, _ct);

        Assert.NotNull(state.ActionError);
        Assert.Single(state.Items); // it is still in the list: nothing was deleted as far as we know
        Assert.Equal(1, state.TotalCount);
        Assert.False(state.IsBusy(item));
    }

    [Fact]
    public async Task PressingTwiceOnTheSameItem_IsDoneOnce()
    {
        Library.Months.Add(new("2026-12", 5));
        var item = Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        await state.LoadAsync(_ct);
        Library.ActionGate = new TaskCompletionSource(); // the answer of the server is slow

        var firstPress = state.DeleteForeverAsync(item, _ct);
        await TestApp.WaitUntilAsync(() => Library.DeleteForeverRequests.Count == 1);
        Assert.True(state.IsBusy(item));

        await state.DeleteForeverAsync(item, _ct); // a second press
        await state.RestoreAsync(item, _ct); // another button of the same item
        Assert.Single(Library.DeleteForeverRequests);
        Assert.Empty(Library.RestoreRequests);

        Library.ActionGate.SetResult();
        await firstPress;

        Assert.Empty(state.Items);
        Assert.False(state.IsBusy(item));
    }

    // ----- Empty trash -----

    [Fact]
    public async Task EmptyTrash_ClearsTheList()
    {
        Library.Months.Add(new("2026-12", 5));
        Library.PutInTrash("2026-12", 1);
        Library.PutInTrash("2026-12", 3);
        var state = await StartAsync();
        await state.LoadAsync(_ct);

        await state.EmptyAsync(_ct);

        Assert.Equal(1, Library.EmptyRequests);
        Assert.Empty(state.Items);
        Assert.Equal(0, state.TotalCount);
        Assert.True(state.IsEmpty);
        Assert.False(state.HasMore);
        Assert.False(state.IsEmptying);
        Assert.Null(state.ActionError);
        Assert.Empty(Library.TrashedIds);
    }

    [Fact]
    public async Task EmptyTrash_WithMorePages_ClearsThemAll()
    {
        Library.Months.Add(new("2026-12", 8));
        Library.TrashPageSize = 2;
        for (var i = 0; i < 5; i++)
        {
            Library.PutInTrash("2026-12", i);
        }

        var state = await StartAsync();
        await state.LoadAsync(_ct);
        Assert.True(state.HasMore);

        await state.EmptyAsync(_ct);

        Assert.True(state.IsEmpty);
        Assert.False(state.HasMore); // "Show more" is gone too: there is nothing more
    }

    [Fact]
    public async Task EmptyTrash_Refused_KeepsTheListAndShowsAMessage()
    {
        Library.Months.Add(new("2026-12", 5));
        Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        await state.LoadAsync(_ct);
        Library.TrashRequestsFail = true;

        await state.EmptyAsync(_ct);

        Assert.NotNull(state.ActionError);
        Assert.Single(state.Items);
        Assert.False(state.IsEmptying);
    }

    [Fact]
    public async Task ItemsCannotBeChanged_WhileTheTrashIsBeingEmptied()
    {
        Library.Months.Add(new("2026-12", 5));
        var item = Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        await state.LoadAsync(_ct);
        Library.ActionGate = new TaskCompletionSource();

        var emptying = state.EmptyAsync(_ct);
        await TestApp.WaitUntilAsync(() => Library.EmptyRequests == 1);
        Assert.True(state.IsEmptying);

        await state.RestoreAsync(item, _ct); // too late to restore: everything is on its way out
        await state.EmptyAsync(_ct); // and a second "empty" does nothing
        Assert.Empty(Library.RestoreRequests);
        Assert.Equal(1, Library.EmptyRequests);

        Library.ActionGate.SetResult();
        await emptying;
        Assert.True(state.IsEmpty);
    }

    // ----- Errors -----

    [Fact]
    public async Task ServerError_ShowsAMessage_TryAgainWorks()
    {
        Library.Months.Add(new("2026-12", 5));
        Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        _app.Server.IsDown = true;

        await state.LoadAsync(_ct);

        Assert.NotNull(state.LoadError);
        Assert.False(state.IsLoaded);
        Assert.False(state.IsEmpty); // "cannot load" is not the same as "the trash is empty"

        _app.Server.IsDown = false;
        await state.LoadAsync(_ct); // "Try again"

        Assert.Null(state.LoadError);
        Assert.Single(state.Items);
    }

    [Fact]
    public async Task Changed_IsRaised_WhenTheListChanges()
    {
        Library.Months.Add(new("2026-12", 5));
        var item = Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        var changes = 0;
        state.Changed += () => changes++;

        await state.LoadAsync(_ct);
        var afterLoad = changes;
        await state.RestoreAsync(item, _ct);

        Assert.True(afterLoad > 0);
        Assert.True(changes > afterLoad);
    }

    // ----- The server is back (task 3.4): what failed to load is tried again by itself -----

    [Fact]
    public async Task RetryFailed_LoadsTheFirstPageAgain()
    {
        Library.Months.Add(new("2026-12", 5));
        Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        _app.Server.IsDown = true;
        await state.LoadAsync(_ct);
        Assert.NotNull(state.LoadError);

        _app.Server.IsDown = false;
        await state.RetryFailedAsync(_ct);

        Assert.Null(state.LoadError);
        Assert.True(state.IsLoaded);
        Assert.Single(state.Items);
    }

    [Fact]
    public async Task RetryFailed_AfterAFailedShowMore_LoadsTheNextPage()
    {
        Library.Months.Add(new("2026-12", 5));
        Library.TrashPageSize = 2;
        Library.PutInTrash("2026-12", 0);
        Library.PutInTrash("2026-12", 1);
        Library.PutInTrash("2026-12", 2);
        var state = await StartAsync();
        await state.LoadAsync(_ct);
        _app.Server.IsDown = true;
        await state.ShowMoreAsync(_ct);
        Assert.NotNull(state.LoadError);
        Assert.Equal(2, state.Items.Count);

        _app.Server.IsDown = false;
        await state.RetryFailedAsync(_ct);

        Assert.Null(state.LoadError);
        Assert.Equal(3, state.Items.Count);
    }

    [Fact]
    public async Task RetryFailed_WhenNothingFailed_AsksTheServerNothing()
    {
        Library.Months.Add(new("2026-12", 5));
        Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        await state.LoadAsync(_ct);
        _app.Server.Log.Clear();

        await state.RetryFailedAsync(_ct);

        Assert.Empty(_app.Server.Log);
    }

    [Fact]
    public async Task RetryFailed_DoesNotRepeatARestoreThatFailed()
    {
        Library.Months.Add(new("2026-12", 5));
        var item = Library.PutInTrash("2026-12", 1);
        var state = await StartAsync();
        await state.LoadAsync(_ct);
        _app.Server.IsDown = true;
        await state.RestoreAsync(item, _ct);
        Assert.NotNull(state.ActionError);
        _app.Server.IsDown = false;
        Library.RestoreRequests.Clear();

        await state.RetryFailedAsync(_ct); // the person decides whether to restore again

        Assert.Empty(Library.RestoreRequests);
    }
}
