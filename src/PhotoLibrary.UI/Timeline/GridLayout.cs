namespace PhotoLibrary.UI.Timeline;

/// <summary>
/// The shape of the photo grid: how many square cells fit in a row, and how big they are.
/// Every cell is a square, so the height of a month is known from its number of photos, before any photo
/// is loaded. That keeps the scroll bar right from the start and nothing jumps while photos arrive.
/// </summary>
/// <param name="Columns">Cells in one row.</param>
/// <param name="CellSize">Width and height of one cell in pixels (0 while the width is not known).</param>
public readonly record struct GridLayout(int Columns, double CellSize)
{
    /// <summary>The space between cells, in pixels. The style sheet uses the same number.</summary>
    public const double Gap = 4;

    /// <summary>Never fewer columns than this, even on a very narrow screen.</summary>
    public const int MinColumns = 3;

    /// <summary>A grid at least this wide (a tablet or a computer) gets bigger cells.</summary>
    public const double WideGridFrom = 600;

    /// <summary>The smallest cell on a narrow grid (a phone).</summary>
    public const double SmallestPhoneCell = 110;

    /// <summary>The smallest cell on a wide grid.</summary>
    public const double SmallestWideCell = 180;

    /// <summary>The layout for a grid that is <paramref name="gridWidth"/> pixels wide.</summary>
    public static GridLayout ForWidth(double gridWidth)
    {
        if (gridWidth <= 0)
        {
            return new GridLayout(MinColumns, 0);
        }

        var smallestCell = gridWidth < WideGridFrom ? SmallestPhoneCell : SmallestWideCell;
        var columns = Math.Max(MinColumns, (int)Math.Floor((gridWidth + Gap) / (smallestCell + Gap)));
        var cellSize = Math.Max(0, (gridWidth - ((columns - 1) * Gap)) / columns);
        return new GridLayout(columns, cellSize);
    }

    /// <summary>How many rows <paramref name="items"/> cells need.</summary>
    public int RowsFor(int items) => items <= 0 ? 0 : (items + Columns - 1) / Columns;

    /// <summary>The height of a block of <paramref name="items"/> cells: the rows plus the gaps between them.</summary>
    public double HeightFor(int items) => HeightOfRows(RowsFor(items));

    /// <summary>
    /// The height of the rows that still have to be loaded, when <paramref name="loaded"/> of <paramref name="total"/>
    /// cells are there. The rest starts on a new row, so a half full last row is counted as loaded.
    /// </summary>
    public double RestHeight(int total, int loaded) => HeightOfRows(Math.Max(0, RowsFor(total) - RowsFor(loaded)));

    // No height while the width (and so the cell size) is not known.
    private double HeightOfRows(int rows) => rows <= 0 || CellSize <= 0 ? 0 : (rows * CellSize) + ((rows - 1) * Gap);
}
