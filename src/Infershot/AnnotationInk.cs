using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Infershot;

internal enum Tool
{
    None, Freehand, Line, Arrow, DoubleArrow, Rectangle, Cross, Question, Repair, Text, CustomStamp, Undo, Redo, Erase
}

internal sealed class AnnotationHistory(int limit)
{
    private readonly LinkedList<Drawing[]> undo = new();
    private readonly Stack<Drawing[]> redo = new();
    private Drawing[] marks = [];
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public DrawingGroup Scene { get; private set; } = Compose([]);

    public void Add(Drawing mark) => Edit([.. marks, mark]);

    public void Clear()
    {
        if (marks.Length > 0) Edit([]);
    }

    private void Edit(Drawing[] next)
    {
        Remember();
        redo.Clear();
        Set(next);
    }

    public void Undo()
    {
        if (undo.Last is not { } last) return;
        redo.Push(marks);
        undo.RemoveLast();
        Set(last.Value);
    }

    public void Redo()
    {
        if (!redo.TryPop(out var next)) return;
        Remember();
        Set(next);
    }

    private void Remember()
    {
        undo.AddLast(marks);
        if (undo.Count > limit) undo.RemoveFirst();
    }

    private void Set(Drawing[] next)
    {
        marks = next;
        Scene = Compose(next);
    }

    private static DrawingGroup Compose(Drawing[] marks)
    {
        var group = new DrawingGroup();
        // Snapshots share frozen annotations, including their freehand paths and text bitmaps.
        foreach (var mark in marks) group.Children.Add(mark);
        group.Freeze();
        return group;
    }
}

internal static class AnnotationInk
{
    private const double ArrowHeadAngle = 28 * Math.PI / 180;
    private static readonly Typeface QuestionFont = new("Segoe UI");
    private static readonly Point[][] RepairPolygons =
    [
        [new(12.38, 9.63), new(21.89, 19.14), new(19.78, 21.3), new(10.27, 11.74)],
        [new(17.5, 10.1), new(16.36, 9.91), new(4.97, 21.25), new(2.86, 19.14),
         new(10.27, 11.74), new(8.5, 9.96), new(7.78, 10.66), new(6.33, 9.25),
         new(6.33, 12.11), new(5.63, 12.81), new(2.11, 9.25), new(2.81, 8.55),
         new(5.62, 8.55), new(4.22, 7.14), new(7.78, 3.58), new(9.89, 2.7),
         new(12, 3.58), new(9.89, 5.74), new(11.3, 7.14), new(10.59, 7.85),
         new(12.38, 9.63), new(14.2, 7.75), new(14, 6.63), new(14.3, 5.1),
         new(15.5, 3.6), new(17.5, 3.11), new(19.08, 3.53), new(16.41, 6.2),
         new(17.91, 7.7), new(20.58, 5.03), new(21, 6.63), new(20.6, 8.2), new(19.2, 9.7)]
    ];

    internal static Pen Stroke(Brush brush, double width)
    {
        var pen = new Pen(brush, width)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    internal static Drawing Compose(Action<DrawingContext> paint)
    {
        var group = new DrawingGroup();
        using (var drawing = group.Open()) paint(drawing);
        group.Freeze();
        return group;
    }

    internal static void Path(DrawingContext drawing, Brush? fill, Pen? pen, IReadOnlyList<Point> points,
        bool closed = false)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(points[0], fill is not null, closed);
            for (var i = 1; i < points.Count; i++) path.LineTo(points[i], true, false);
        }
        geometry.Freeze();
        drawing.DrawGeometry(fill, pen, geometry);
    }

    internal static void Shape(DrawingContext drawing, Tool kind, Point start, Point end, Pen pen)
    {
        if (kind == Tool.Rectangle)
        {
            // Pillow's rectangle stroke extends inward from its nominal box.
            var box = new Rect(start, end);
            if (box.Width <= pen.Thickness || box.Height <= pen.Thickness)
                drawing.DrawRectangle(pen.Brush, null, box);
            else
            {
                box.Inflate(-pen.Thickness / 2, -pen.Thickness / 2);
                drawing.DrawRectangle(null, pen, box);
            }
            return;
        }

        if (kind is Tool.Arrow or Tool.DoubleArrow)
            Arrow(drawing, start, end, pen, Math.Max(14, pen.Thickness * 5.4), kind == Tool.DoubleArrow);
        else
            drawing.DrawLine(pen, start, end);
    }

    internal static void Arrow(DrawingContext drawing, Point start, Point end, Pen pen, double headLength, bool doubleHead)
    {
        var delta = end - start;
        var distance = delta.Length;
        if (distance == 0) return;
        var direction = delta / distance;
        var headCount = doubleHead ? 2 : 1;
        var depth = Math.Min(headLength * Math.Cos(ArrowHeadAngle), distance / headCount);
        var back = direction * depth;
        var side = ArrowHeadSide(direction, depth);
        var endBase = end - back;
        if (depth * headCount < distance)
            drawing.DrawLine(pen, doubleHead ? start + back : start, endBase);
        else if (doubleHead)
        {
            Path(drawing, pen.Brush, null, [start, endBase + side, end, endBase - side], closed: true);
            return;
        }

        FillArrowHead(drawing, pen.Brush, end, endBase, side);
        if (doubleHead)
            FillArrowHead(drawing, pen.Brush, start, start + back, side);
    }

    internal static void ArrowHead(DrawingContext drawing, Brush fill, Point start, Point end, double length)
    {
        var direction = end - start;
        if (direction.LengthSquared == 0) return;
        direction.Normalize();
        var depth = length * Math.Cos(ArrowHeadAngle);
        FillArrowHead(drawing, fill, end, end - direction * depth, ArrowHeadSide(direction, depth));
    }

    private static Vector ArrowHeadSide(Vector direction, double depth) =>
        new Vector(-direction.Y, direction.X) * (depth * Math.Tan(ArrowHeadAngle));

    private static void FillArrowHead(DrawingContext drawing, Brush fill, Point tip, Point baseCenter, Vector side) =>
        Path(drawing, fill, null, [tip, baseCenter + side, baseCenter - side], closed: true);

    internal static void Stamp(DrawingContext drawing, Tool kind, Point center, double size, Pen pen, string? symbol = null)
    {
        var half = size / 2;
        switch (kind)
        {
            case Tool.Cross:
                drawing.DrawLine(pen, center + new Vector(-half, -half), center + new Vector(half, half));
                drawing.DrawLine(pen, center + new Vector(half, -half), center + new Vector(-half, half));
                break;
            case Tool.Question:
            case Tool.CustomStamp:
                var text = new FormattedText(symbol ?? "?", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    QuestionFont, Math.Max(16, Math.Round(size)), pen.Brush, 1);
                drawing.DrawText(text, center - new Vector(text.Width / 2, text.Height / 2));
                break;
            case Tool.Repair:
                // Same crossed-tools polygons as the Python tool.
                foreach (var polygon in RepairPolygons)
                {
                    Point[] points = [.. polygon.Select(point =>
                        center + new Vector(point.X - 12, point.Y - 12) * (size / 24))];
                    Path(drawing, pen.Brush, null, points, closed: true);
                }
                break;
        }
    }
}
