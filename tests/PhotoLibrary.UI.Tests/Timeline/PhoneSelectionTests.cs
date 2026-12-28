using PhotoLibrary.UI.Components.Timeline;
using PhotoLibrary.UI.Connect;
using PhotoLibrary.UI.Tests.Connect;
using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>Task 5.1g: the real grid component and the phone's Back button together (the script is not there: the tests say what the finger did).</summary>
public sealed class PhoneSelectionTests : IDisposable
{
    private const string Dec = "2025-12";

    private readonly TestApp _app = new();
    private readonly BackController _back = new();

    public PhoneSelectionTests() => _back.PageChanged("");

    public void Dispose() => _app.Dispose();

    private async Task OnThePhotosPageAsync(Func<TimelineGrid, Task> use)
    {
        if (_app.Server.Timeline.Months.Count == 0)
        {
            _app.Server.Timeline.Months.Add(new(Dec, 5));
            await _app.LoginAsync();
        }

        await FirstDraw.UseAsync<TimelineGrid>(
            new() { [nameof(TimelineGrid.AllowSelect)] = true, [nameof(TimelineGrid.LongPressSelects)] = true },
            async grid =>
            {
                await grid.OnVisibility([new TimelineGrid.VisibilityChange(Dec, Rest: false, Near: true)]);
                await use(grid);
            },
            new TimelineClient(_app.Api), new TrashClient(_app.Api), _back);
    }

    private static string Photo(int index) => FakeTimeline.Id(Dec, index).ToString("D");

    [Fact]
    public Task Back_EndsTheSelection_AndTheNextBackLeavesTheApp() => OnThePhotosPageAsync(async grid =>
    {
        Assert.True(grid.OnDragStart(Photo(1)));
        grid.OnDragTo(Photo(3));
        grid.OnDragEnd();
        Assert.Equal(BackAction.EndSelection, _back.Current);

        await _back.HandleBackAsync();

        Assert.Equal(BackAction.MoveToBackground, _back.Current);
    });

    [Fact]
    public async Task Logout_EndsTheSelection()
    {
        // Logging out, another tab and another server all leave the Photos page.
        await OnThePhotosPageAsync(grid =>
        {
            Assert.True(grid.OnDragStart(Photo(1)));
            Assert.Equal(BackAction.EndSelection, _back.Current);
            return Task.CompletedTask;
        });

        Assert.Equal(BackAction.MoveToBackground, _back.Current); // no old selection takes the Back button
        await OnThePhotosPageAsync(_ =>
        {
            Assert.Equal(BackAction.MoveToBackground, _back.Current); // and the page starts with nothing selected
            return Task.CompletedTask;
        });
    }
}
