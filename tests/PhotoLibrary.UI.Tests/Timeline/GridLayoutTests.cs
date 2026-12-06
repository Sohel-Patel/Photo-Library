using PhotoLibrary.UI.Timeline;

namespace PhotoLibrary.UI.Tests.Timeline;

/// <summary>How many square cells fit in a row, and how tall a block of cells is.</summary>
public sealed class GridLayoutTests
{
    // The grid is 32 px narrower than the screen (16 px of space on each side of the page).
    private const double Phone390Grid = 390 - 32;
    private const double Desktop1280Grid = 1168; // the page is at most 1200 px wide, minus the same 32 px

    [Fact]
    public void Phone390_Gets3Columns()
    {
        var layout = GridLayout.ForWidth(Phone390Grid);

        Assert.Equal(3, layout.Columns);
        Assert.InRange(layout.CellSize, 110, 125); // big enough to see, and three of them fill the row exactly
        Assert.Equal(Phone390Grid, (layout.Columns * layout.CellSize) + ((layout.Columns - 1) * GridLayout.Gap), precision: 6);
    }

    [Fact]
    public void Desktop1280_Gets6Columns()
    {
        var layout = GridLayout.ForWidth(Desktop1280Grid);

        Assert.Equal(6, layout.Columns);
        Assert.InRange(layout.CellSize, 180, 200);
    }

    [Fact]
    public void VeryNarrowScreen_StillGets3Columns()
    {
        var layout = GridLayout.ForWidth(200);

        Assert.Equal(3, layout.Columns);
        Assert.True(layout.CellSize > 0);
    }

    [Fact]
    public void BlockHeight_CountsRowsAndGaps()
    {
        var layout = new GridLayout(Columns: 3, CellSize: 100);

        Assert.Equal(100, layout.HeightFor(3)); // one full row
        Assert.Equal(308, layout.HeightFor(7)); // 3 rows (the last one is not full): 3 x 100 + 2 gaps of 4
        Assert.Equal(204, layout.HeightFor(4)); // 2 rows + 1 gap
    }

    [Fact]
    public void NoItems_HaveNoHeight()
    {
        var layout = new GridLayout(Columns: 3, CellSize: 100);

        Assert.Equal(0, layout.HeightFor(0));
        Assert.Equal(0, layout.RestHeight(total: 5, loaded: 5));
        Assert.Equal(0, GridLayout.ForWidth(0).HeightFor(50)); // the width is not known yet
    }

    [Fact]
    public void LoadedPartPlusRest_AddsUpToTheWholeMonth()
    {
        var layout = new GridLayout(Columns: 3, CellSize: 100);

        // 10 items: 4 rows. 4 are loaded (2 rows), so the rest is 2 rows. The grid puts one gap between the two blocks.
        var whole = layout.HeightFor(10);
        var loadedPlusRest = layout.HeightFor(4) + GridLayout.Gap + layout.RestHeight(total: 10, loaded: 4);

        Assert.Equal(whole, loadedPlusRest);
    }
}
