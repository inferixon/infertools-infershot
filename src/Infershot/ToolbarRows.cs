namespace Infershot;

internal readonly record struct ToolbarRows(int Items, int RowCount)
{
    public static int FitColumns(double width, double pitch) =>
        Math.Max(1, (int)Math.Floor(width / pitch));

    public static ToolbarRows Fit(int items, int columns) =>
        new(items, items == 0 ? 0 : (items - 1) / columns + 1);

    public int InRow(int row, bool extraFirst = true) =>
        Items / RowCount + ((extraFirst ? row : RowCount - 1 - row) < Items % RowCount ? 1 : 0);
}
