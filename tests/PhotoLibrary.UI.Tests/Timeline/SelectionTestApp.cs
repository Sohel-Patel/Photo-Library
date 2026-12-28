using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>The grid's state, the selection and Delete / Undo together, against the pretend server. Short helpers keep each test a list of steps.</summary>
internal sealed class SelectionTestApp : IDisposable
{
    public TestApp App { get; } = new();

    public FakeTimeline Library => App.Server.Timeline;

    public TimelineState Timeline { get; private set; } = null!;

    public SelectionState Selection { get; private set; } = null!;

    public DeleteSelectedState Deletion { get; private set; } = null!;

    /// <summary>Everything the script was told, in order.</summary>
    public List<SelectionChange> Painted { get; } = [];

    /// <summary>Logs in and loads the list of months. <paramref name="load"/>: these months are near the screen and load their first page.</summary>
    public async Task StartAsync(int maxLoadedItems = TimelineState.DefaultMaxLoadedItems, params string[] load)
    {
        await App.LoginAsync();
        Timeline = new TimelineState(new TimelineClient(App.Api), maxLoadedItems);
        Selection = new SelectionState(Timeline);
        Selection.Painted += Painted.Add;
        Deletion = new DeleteSelectedState(Timeline, Selection, new TrashClient(App.Api), App.Clock);
        await Timeline.LoadMonthsAsync(CancellationToken.None);
        foreach (var month in load)
        {
            Timeline.SetNear(month, true);
        }

        await Timeline.LoadPendingAsync(CancellationToken.None);
    }

    public MonthState Month(string key) => Timeline.Months.Single(month => month.Key == key);

    public static Guid Id(string month, int index) => FakeTimeline.Id(month, index);

    public bool Click(string month, int index) => Selection.Click(Id(month, index));

    public Task RangeToAsync(string month, int index) => Selection.SelectRangeAsync(Id(month, index), CancellationToken.None);

    public Task HeaderAsync(string month) => Selection.ToggleMonthAsync(month, CancellationToken.None);

    public Task DeleteAsync() => Deletion.DeleteAsync(CancellationToken.None);

    public Task UndoAsync() => Deletion.UndoAsync(CancellationToken.None);

    /// <summary>The numbers of the selected photos of a month, in the order of the grid.</summary>
    public int[] SelectedIn(string month) => [.. Enumerable.Range(0, 3000).Where(i => Selection.IsSelected(Id(month, i)))];

    public void Dispose()
    {
        Deletion?.Dispose();
        App.Dispose();
    }
}
