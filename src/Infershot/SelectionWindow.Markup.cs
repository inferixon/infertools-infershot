using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Infershot;

internal sealed partial class SelectionWindow
{
    private static readonly Brush DefaultInk = FrozenBrush(255, 255, 32, 32);
    private readonly DrawingGroup preview = new();
    private Brush ink = DefaultInk;
    private Pen strokePen = null!;
    private Pen inkPen = null!;
    private ToolbarTool? activeTool;
    private Tool tool => activeTool?.Kind ?? Tool.None;
    private int colorIndex;
    private int width;
    private MarkDraft? draft;
    private MouseButton? shapeButton;
    private Point pressPoint;

    private sealed class MarkDraft(Tool kind, Point start, Pen pen)
    {
        public Tool Kind { get; } = kind;
        public Point Start { get; } = start;
        public Point End { get; set; } = start;
        public Pen Pen { get; } = pen;
        public double Size { get; set; }
        public string? Symbol { get; init; }
        public StampImage? Image { get; init; }
        public List<Point>? Points { get; } = kind == Tool.Freehand ? [start] : null;
    }

    private bool ToolbarAvailable => !saving && editor is null && drag == Drag.None && shapeButton is null;
    private static bool IsShape(Tool kind) => kind is Tool.Line or Tool.Arrow or Tool.DoubleArrow or Tool.Rectangle;

    private void SelectTool(ToolbarTool next)
    {
        if (!ToolbarAvailable) return;
        DiscardPending();
        activeTool = activeTool == next ? null : next;
        toolbar.Refresh();
        trace($"toolbar tool={tool}");
    }

    private void SelectColor(int index)
    {
        if (!ToolbarAvailable) return;
        colorIndex = index;
        ink = settings.Markup.Colors[index];
        strokePen = AnnotationInk.Stroke(ink, width);
        inkPen = FrozenPen(ink, 1);
        toolbar.Refresh();
        trace($"annotation color={ink}");
    }

    private void SelectWidth(int thickness)
    {
        if (!ToolbarAvailable) return;
        width = thickness;
        strokePen = AnnotationInk.Stroke(ink, width);
        toolbar.Refresh();
        trace($"annotation width={width}");
    }

    private void NavigateHistory(bool redo)
    {
        if (saving) return;
        if (!DiscardPending())
        {
            if (redo) history.Redo();
            else history.Undo();
        }
        toolbar.Refresh();
        Draw();
    }

    private void ClearAnnotations()
    {
        if (!ToolbarAvailable) return;
        DiscardPending();
        history.Clear();
        activeTool = null;
        toolbar.Refresh();
        Draw();
    }

    private bool DiscardPending()
    {
        var pending = draft is not null || drag != Drag.None || editor is not null;
        drag = Drag.None;
        shapeButton = null;
        if (surface.IsMouseCaptured) surface.ReleaseMouseCapture();
        textDraft = Rect.Empty;
        ClearDraft();
        if (editor is not null) EndEditor(false);
        return pending;
    }

    private void ClearDraft()
    {
        draft = null;
        preview.Children.Clear();
    }

    private bool TryBeginMark(Point point, MouseButton button)
    {
        var options = settings.Markup;
        if (draft is { } pending)
        {
            var finish = pending.Kind switch
            {
                Tool.Line => options.LineFinish.Matches(button) || options.LineStart.Matches(button),
                Tool.Arrow => options.ArrowFinish.Matches(button) || options.ArrowStart.Matches(button),
                _ => false
            };
            if (selection.Contains(point) && (finish || pending.Kind == tool && button == MouseButton.Left))
                CompleteShape(point);
            return true;
        }
        if (!HasSelection || !selection.Contains(point)) return false;

        var shortcut = options.LineStart.Matches(button) ? Tool.Line
            : options.ArrowStart.Matches(button) ? Tool.Arrow : Tool.None;
        var kind = shortcut != Tool.None ? shortcut
            : button == MouseButton.Left && HitTest(point) == Drag.Move ? tool : Tool.None;
        if (kind is Tool.None or Tool.Text) return false;

        pressPoint = point;
        if (IsShape(kind))
        {
            draft = new MarkDraft(kind, point, strokePen);
            shapeButton = button;
            toolbar.Refresh();
        }
        else
        {
            drag = Drag.Mark;
            if (kind == Tool.Freehand) draft = new MarkDraft(kind, point, strokePen);
            else
            {
                var size = kind switch
                {
                    Tool.Cross => options.CrossSize,
                    Tool.Question or Tool.CustomStamp => options.QuestionSize,
                    _ => options.RepairSize
                };
                var half = Math.Min(size, Math.Min(selection.Width, selection.Height)) / 2;
                var center = new Point(Math.Clamp(point.X, selection.Left + half, selection.Right - half),
                    Math.Clamp(point.Y, selection.Top + half, selection.Bottom - half));
                draft = new MarkDraft(kind, center, strokePen)
                {
                    Size = half * 2, Symbol = activeTool?.Symbol, Image = activeTool?.Image
                };
            }
            DrawDraft(draft);
        }
        surface.CaptureMouse();
        Cursor = Cursors.Cross;
        return true;
    }

    private bool TryEndMark(Point point, MouseButton button)
    {
        if (shapeButton == button)
        {
            shapeButton = null;
            surface.ReleaseMouseCapture();
            if ((point - pressPoint).LengthSquared >= 9) CompleteShape(ClampToSelection(point));
            return true;
        }

        if (drag != Drag.Mark || button != MouseButton.Left || draft is not { } mark) return false;
        if (point != pressPoint) UpdateMark(point);
        if (mark.Points is { Count: > 1 } points)
            history.Add(AnnotationInk.Compose(drawing => AnnotationInk.Path(drawing, null, mark.Pen, points)));
        else if (mark.Points is null)
            history.Add(AnnotationInk.Compose(drawing => PaintDraft(drawing, mark)));

        drag = Drag.None;
        surface.ReleaseMouseCapture();
        ClearDraft();
        toolbar.Refresh();
        Draw();
        return true;
    }

    private void CompleteShape(Point end)
    {
        if (draft is not { } mark || (end - mark.Start).LengthSquared < 9 ||
            (mark.Kind == Tool.Rectangle && Math.Min(Math.Abs(end.X - mark.Start.X), Math.Abs(end.Y - mark.Start.Y)) < 3))
            return;

        mark.End = end;
        history.Add(AnnotationInk.Compose(drawing => PaintDraft(drawing, mark)));
        ClearDraft();
        toolbar.Refresh();
        Draw();
    }

    private Point ClampToSelection(Point point) =>
        new(Math.Clamp(point.X, selection.Left, selection.Right), Math.Clamp(point.Y, selection.Top, selection.Bottom));

    private void UpdateMark(Point point)
    {
        if (draft is not { } mark) return;
        if (IsShape(mark.Kind))
        {
            if (shapeButton is null && !selection.Contains(point)) return;
            var end = ClampToSelection(point);
            if (mark.End == end) return;
            mark.End = end;
        }
        else if (mark.Points is { } points)
        {
            var end = ClampToSelection(point);
            var previous = points[^1];
            if (previous == end) return;
            points.Add(end);
            // Append the new segment without replaying the entire live stroke.
            var segment = new GeometryDrawing(null, mark.Pen, new LineGeometry(previous, end));
            segment.Freeze();
            preview.Children.Add(segment);
            return;
        }
        else
        {
            if (point == pressPoint && mark.End == mark.Start) return;
            var center = mark.Start;
            var maxHalf = Math.Min(128, Math.Min(Math.Min(center.X - selection.Left, selection.Right - center.X),
                Math.Min(center.Y - selection.Top, selection.Bottom - center.Y)));
            var half = Math.Min(maxHalf, Math.Max(8, Math.Max(Math.Abs(point.X - center.X), Math.Abs(point.Y - center.Y))));
            mark.End = point;
            if (mark.Size == half * 2) return;
            mark.Size = half * 2;
        }
        DrawDraft(mark);
    }

    private void DrawDraft(MarkDraft mark)
    {
        using var drawing = preview.Open();
        if (mark.Points is null) PaintDraft(drawing, mark);
    }

    private static void PaintDraft(DrawingContext drawing, MarkDraft mark)
    {
        if (IsShape(mark.Kind))
        {
            if (mark.Start != mark.End) AnnotationInk.Shape(drawing, mark.Kind, mark.Start, mark.End, mark.Pen);
        }
        else if (mark.Image is { } image)
            image.Draw(drawing, mark.Start, mark.Size);
        else AnnotationInk.Stamp(drawing, mark.Kind, mark.Start, mark.Size, mark.Pen, mark.Symbol);
    }
}
