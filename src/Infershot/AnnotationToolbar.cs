using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Infershot;

internal sealed class AnnotationToolbar : Canvas
{
    internal const int ButtonSize = 34;
    private const int Gap = 8;
    private const int ActionGap = 24;
    private static readonly Brush IconInk = Brush("#96bfdf");
    private static readonly Brush BorderInk = Brush("#70465b70");
    private static readonly Brush ButtonFill = Brush("#25111827");
    private static readonly Brush SelectedFill = Brush("#4024364a");
    private static ControlTemplate? buttonTemplate;
    private static readonly Effect HoverGlow = CreateGlow();
    internal static IReadOnlyList<ToolbarTool> BuiltInTools { get; } =
    [
        new(Tool.Freehand, "freehand", "Freehand"), new(Tool.Line, "line", "Line"),
        new(Tool.Arrow, "arrow", "Arrow"), new(Tool.DoubleArrow, "double_arrow", "Double arrow"),
        new(Tool.Rectangle, "rectangle", "Rectangle"), new(Tool.Cross, "cross", "Cross"),
        new(Tool.Question, "question", "Question mark"), new(Tool.Repair, "repair", "Repair stamp"),
        new(Tool.Text, "text", "Text annotation"), new(Tool.Undo, "undo", "Undo"),
        new(Tool.Redo, "redo", "Redo"), new(Tool.Erase, "erase", "Clear annotations")
    ];

    private sealed record Entry(Border Slot, Button Button, Image Icon, Func<bool>? Selected, Func<bool>? Enabled);

    private readonly List<Entry> entries = [];
    private readonly int actionIndex;
    private readonly Border more;
    private Rect placedSelection;
    private Rect placedMonitor;
    private Size layoutSize;
    private bool singleRow;
    private int page;

    public AnnotationToolbar(MarkupOptions options, ToolbarOptions layout, Func<ToolbarTool?> selectedTool,
        Func<int> selectedColor, Func<int> selectedWidth, Action<ToolbarTool> selectTool, Action<int> selectColor,
        Action<int> selectWidth, Action undo, Action redo, Action erase, Func<bool> canUndo, Func<bool> canRedo)
    {
        var enabled = layout.Ordered.Where(tool => layout.Enabled.Contains(tool.Id)).ToArray();
        var coreTools = enabled.Count(tool => tool.Kind != Tool.CustomStamp);
        var colorCount = Math.Min(options.Colors.Length, ToolbarOptions.MaxIcons - coreTools - options.Widths.Length);
        var stampBudget = ToolbarOptions.MaxIcons - coreTools - options.Widths.Length - colorCount;
        var tools = enabled.Where(tool => tool.Kind != Tool.CustomStamp || stampBudget-- > 0).ToArray();
        var firstAction = Array.FindIndex(tools, tool => tool.IsAction);
        if (firstAction < 0) firstAction = tools.Length;
        foreach (var tool in tools.Take(firstAction)) AddTool(tool);

        for (var index = 0; index < colorCount; index++)
        {
            var colorIndex = index;
            var color = options.Colors[index];
            Add($"Color {index + 1} {color.Color.ToString()[3..]}",
                Icon(drawing => drawing.DrawEllipse(color, null, new Point(17, 17), 9, 9)),
                () => selectColor(colorIndex), () => selectedColor() == colorIndex);
        }
        foreach (var width in options.Widths)
        {
            Add($"Stroke width {width}", Icon(drawing =>
                    drawing.DrawLine(AnnotationInk.Stroke(IconInk, Math.Min(12, width)), new(8, 25), new(26, 9))),
                () => selectWidth(width), () => selectedWidth() == width);
        }
        actionIndex = entries.Count;
        foreach (var tool in tools.Skip(firstAction)) AddTool(tool);
        more = Slot(CreateButton("Next toolbar page", Icon(drawing =>
        {
            foreach (var x in new[] { 9, 17, 25 })
                drawing.DrawEllipse(IconInk, null, new Point(x, 17), 2, 2);
        }), () =>
        {
            page++;
            layoutSize = default;
            Place(placedSelection, placedMonitor);
        }));
        more.Visibility = Visibility.Collapsed;
        Children.Add(more);

        void AddTool(ToolbarTool tool)
        {
            var image = DrawTool(tool);
            switch (tool.Kind)
            {
                case Tool.Undo: Add(tool.Name, image, undo, enabled: canUndo); break;
                case Tool.Redo: Add(tool.Name, image, redo, enabled: canRedo); break;
                case Tool.Erase: Add(tool.Name, image, erase); break;
                default: Add(tool.Name, image, () => selectTool(tool), () => selectedTool() == tool); break;
            }
        }

        Visibility = Visibility.Collapsed;
        // The gaps are transparent to capture gestures, but disabled buttons
        // consume clicks just like the corresponding Python hitboxes.
        MouseDown += (_, e) => e.Handled = true;
        MouseUp += (_, e) => e.Handled = true;
        Refresh();
    }

    private void LayoutButtons(double selectionWidth, Size available)
    {
        var extraActionGap = actionIndex > 0 && actionIndex < entries.Count ? ActionGap - Gap : 0;
        var fullWidth = entries.Count * (ButtonSize + Gap) - Gap + extraActionGap;
        var fitsSelection = entries.Count <= 1 || selectionWidth >= fullWidth;
        if (layoutSize == available && singleRow == fitsSelection) return;
        layoutSize = available;
        singleRow = fitsSelection;

        // Page only when two rows of full-size buttons would exceed the monitor.
        var columns = ToolbarRows.FitColumns(available.Width + Gap - extraActionGap, ButtonSize + Gap);
        var capacity = singleRow ? Math.Max(2, entries.Count) : Math.Max(2, columns * 2);
        var paged = entries.Count > capacity;
        var pageSize = capacity - 1;
        page = paged ? page % ((entries.Count - 1) / pageSize + 1) : 0;
        var first = page * pageSize;
        var count = paged ? Math.Min(pageSize, entries.Count - first) : entries.Count;
        for (var i = 0; i < entries.Count; i++)
            entries[i].Slot.Visibility = i >= first && i < first + count ? Visibility.Visible : Visibility.Collapsed;
        more.Visibility = paged ? Visibility.Visible : Visibility.Collapsed;

        var visibleCount = count + (paged ? 1 : 0);
        var rows = new ToolbarRows(visibleCount, visibleCount switch
        {
            0 => 0,
            1 => 1,
            _ => singleRow ? 1 : 2
        });
        var index = first;
        var widest = 0;
        for (var row = 0; row < rows.RowCount; row++)
        {
            var x = 0;
            var rowCount = rows.InRow(row, extraFirst: false);
            for (var column = 0; column < rowCount; column++, index++)
            {
                var isMore = index == first + count;
                var slot = isMore ? more : entries[index].Slot;
                if (column > 0) x += !isMore && index == actionIndex ? ActionGap : Gap;
                SetLeft(slot, x);
                SetTop(slot, row * (ButtonSize + Gap));
                x += ButtonSize;
            }
            widest = Math.Max(widest, x);
        }
        Width = widest;
        Height = Math.Max(1, rows.RowCount * (ButtonSize + Gap) - Gap);
    }

    public void Place(Rect selection, Rect monitor)
    {
        placedSelection = selection;
        placedMonitor = monitor;
        LayoutButtons(selection.Width, monitor.Size);
        var scale = Math.Min(1, Math.Min(monitor.Width / Math.Max(1, Width), monitor.Height / Height));
        if (scale == 1) RenderTransform = Transform.Identity;
        else if (RenderTransform is not ScaleTransform current || current.ScaleX != scale)
            RenderTransform = new ScaleTransform(scale, scale);
        var width = Width * scale;
        var height = Height * scale;
        var y = selection.Top - height - Gap >= monitor.Top ? selection.Top - height - Gap
            : selection.Bottom + height + Gap <= monitor.Bottom ? selection.Bottom + Gap
            : Math.Clamp(selection.Top + Gap, monitor.Top, Math.Max(monitor.Top, monitor.Bottom - height));
        SetLeft(this, Math.Clamp(selection.Left, monitor.Left, Math.Max(monitor.Left, monitor.Right - width)));
        SetTop(this, y);
        Visibility = Visibility.Visible;
    }

    public void Refresh()
    {
        foreach (var entry in entries)
        {
            var selected = entry.Selected?.Invoke() == true;
            var enabled = entry.Enabled?.Invoke() != false;
            entry.Button.IsEnabled = enabled;
            entry.Icon.Opacity = enabled ? 1 : .37;
            SetButtonAppearance(entry.Button, selected);
            AutomationProperties.SetItemStatus(entry.Button, selected ? "Selected" : "");
        }
    }

    private void Add(string name, ImageSource source, Action activate, Func<bool>? selected = null,
        Func<bool>? enabled = null)
    {
        var button = CreateButton(name, source, activate);
        var slot = Slot(button);
        entries.Add(new Entry(slot, button, (Image)button.Content, selected, enabled));
        Children.Add(slot);
    }

    private static Border Slot(Button button) =>
        new() { Width = ButtonSize, Height = ButtonSize, Background = Brushes.Transparent, Child = button };

    internal static void SetButtonAppearance(Button button, bool selected)
    {
        button.BorderBrush = selected ? IconInk : BorderInk;
        button.Background = selected ? SelectedFill : ButtonFill;
    }

    internal static Button CreateButton(string name, ImageSource source, Action activate)
    {
        var icon = new Image { Source = source, Width = ButtonSize, Height = ButtonSize };
        var button = new Button
        {
            Width = ButtonSize, Height = ButtonSize, Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), Content = icon, Template = buttonTemplate ??= CreateTemplate(),
            Padding = new Thickness(0)
        };
        SetButtonAppearance(button, false);
        button.Click += (_, _) => activate();
        button.MouseEnter += (_, _) => icon.Effect = HoverGlow;
        button.MouseLeave += (_, _) => icon.Effect = null;
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static ControlTemplate CreateTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(MarginProperty, new Thickness(-1));
        border.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private static Brush Brush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    private static DropShadowEffect CreateGlow()
    {
        var glow = new DropShadowEffect { Color = Colors.White, BlurRadius = 11, ShadowDepth = 0, Opacity = .7 };
        glow.Freeze();
        return glow;
    }

    private static DrawingImage Icon(Action<DrawingContext> paint)
    {
        var icon = new DrawingImage(AnnotationInk.Compose(drawing =>
        {
            drawing.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ButtonSize, ButtonSize));
            paint(drawing);
        }));
        icon.Freeze();
        return icon;
    }

    internal static DrawingImage DrawTool(ToolbarTool entry) => entry.Kind switch
    {
        Tool.Undo => HistoryIcon(1),
        Tool.Redo => HistoryIcon(-1),
        _ => Icon(drawing => PaintTool(drawing, entry))
    };

    private static void PaintTool(DrawingContext drawing, ToolbarTool entry)
    {
        var tool = entry.Kind;
        var pen = AnnotationInk.Stroke(IconInk, 2.7);
        var center = new Point(17, 17);
        switch (tool)
        {
            case Tool.Freehand:
                drawing.DrawGeometry(null, pen, Geometry.Parse("M 6,22 C 11,7 13,25 19,18 S 26,9 28,17"));
                break;
            case Tool.Line:
            case Tool.Arrow:
            case Tool.DoubleArrow:
                Point start = new(7, 25), end = new(27, 9);
                if (tool == Tool.Line) drawing.DrawLine(pen, start, end);
                else AnnotationInk.Arrow(drawing, start, end, pen, 10, tool == Tool.DoubleArrow);
                break;
            case Tool.Rectangle:
                drawing.DrawRectangle(null, AnnotationInk.Stroke(IconInk, 2), new Rect(8, 9, 18, 16));
                break;
            case Tool.Cross:
            case Tool.Repair:
                AnnotationInk.Stamp(drawing, tool, center, tool == Tool.Cross ? 16 : 28, pen);
                break;
            case Tool.Erase:
                drawing.DrawGeometry(null, AnnotationInk.Stroke(IconInk, 2),
                    Geometry.Parse("M7,14 A10,10 0 0 1 24,10 L27,13 M27,7 V13 H21 M27,20 A10,10 0 0 1 10,24 L7,21 M7,27 V21 H13"));
                break;
            case Tool.Text:
            case Tool.Question:
            case Tool.CustomStamp:
                if (entry.Image is { } image)
                {
                    image.Draw(drawing, center, 22);
                    break;
                }
                var text = new FormattedText(entry.Symbol ?? (tool == Tool.Text ? "T" : "?"),
                    System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(UiTypography.Font, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    22, IconInk, 1);
                drawing.DrawText(text, center - new Vector(text.Width / 2, text.Height / 2));
                break;
        }
    }

    internal static DrawingImage AddToolIcon() => Icon(drawing =>
    {
        var pen = AnnotationInk.Stroke(IconInk, 2);
        drawing.DrawLine(pen, new(10, 17), new(24, 17));
        drawing.DrawLine(pen, new(17, 10), new(17, 24));
    });

    private static DrawingImage HistoryIcon(int direction) => Icon(drawing =>
    {
        if (direction < 0) drawing.PushTransform(new ScaleTransform(-1, 1, 17, 17));
        var pen = AnnotationInk.Stroke(IconInk, 2);
        drawing.DrawGeometry(null, pen, Geometry.Parse("M 24,26 C 33,15 26,10 8,10"));
        AnnotationInk.ArrowHead(drawing, IconInk, new(24, 10), new(8, 10), 8);
        if (direction < 0) drawing.Pop();
    });
}
