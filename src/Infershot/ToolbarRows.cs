namespace Infershot;

internal readonly record struct ToolbarRows(int Items, int RowCount)
{
    public static int FitColumns(double width, double pitch) =>
        Math.Clamp((int)Math.Floor(width / pitch), 1, 19);

    public static ToolbarRows Fit(int items, int columns) =>
        new(items, items == 0 ? 0 : (items - 1) / columns + 1);

    public int InRow(int row) => Items / RowCount + (row < Items % RowCount ? 1 : 0);
}
