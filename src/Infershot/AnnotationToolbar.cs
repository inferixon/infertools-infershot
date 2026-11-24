using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Infershot;

internal sealed class AnnotationToolbar : Canvas
{
    private const int ButtonSize = 34;
    private const int Gap = 8;
    private static readonly Brush IconInk = Brush("#96bfdf");
    private static readonly Brush BorderInk = Brush("#70465b70");
    private static readonly Brush ButtonFill = Brush("#25111827");
    private static readonly Brush SelectedFill = Brush("#4024364a");
    private static readonly ControlTemplate Template = CreateTemplate();
    private static readonly Effect HoverGlow = CreateGlow();
    internal static IReadOnlyList<(Tool Tool, string Name)> BuiltInTools { get; } =
    [
        (Tool.Freehand, "Freehand"), (Tool.Line, "Line"), (Tool.Arrow, "Arrow"),
        (Tool.DoubleArrow, "Double arrow"), (Tool.Rectangle, "Rectangle"), (Tool.Cross, "Cross"),
        (Tool.Question, "Question mark"), (Tool.Repair, "Repair stamp"), (Tool.Text, "Text annotation")
    ];

    private sealed record Entry(Border Slot, Button Button, Image Icon, Func<bool>? Selected, Func<bool>? Enabled);

    private readonly List<Entry> entries = [];

    public AnnotationToolbar(double maxWidth, MarkupOptions options, IReadOnlySet<Tool> enabledTools, Func<Tool> selectedTool,
        Func<int> selectedColor, Func<int> selectedWidth, Action<Tool> selectTool, Action<int> selectColor,
        Action<int> selectWidth, Action undo, Action redo, Action erase, Func<bool> canUndo, Func<bool> canRedo)
    {
        foreach (var (tool, name) in BuiltInTools)
            if (enabledTools.Contains(tool))
                Add(name, DrawTool(tool), () => selectTool(tool), () => selectedTool() == tool);
        for (var index = 0; index < options.Colors.Length; index++)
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
        var undoIndex = entries.Count;
        Add("Undo", HistoryIcon(1), undo, enabled: canUndo);
        Add("Redo", HistoryIcon(-1), redo, enabled: canRedo);
        Add("Erase annotations", Icon(drawing =>
        {
            var pen = AnnotationInk.Stroke(IconInk, 2);
            AnnotationInk.Path(drawing, null, pen, [new(9, 22), new(17, 8), new(26, 15), new(18, 28)], closed: true);
            drawing.DrawLine(pen, new(10, 22), new(21, 24));
        }), erase);

        var x = 0;
        var y = 0;
        var widest = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var gap = x == 0 ? 0 : i == undoIndex ? 24 : Gap;
            if (x + gap + ButtonSize > Math.Max(ButtonSize, maxWidth - Gap * 2))
            {
                x = gap = 0;
                y += ButtonSize + Gap;
            }
            x += gap;
            SetLeft(entries[i].Slot, x);
            SetTop(entries[i].Slot, y);
            x += ButtonSize;
            widest = Math.Max(widest, x);
        }
        Width = widest;
        Height = y + ButtonSize;
        Visibility = Visibility.Collapsed;
        // The gaps are transparent to capture gestures, but disabled buttons
        // consume clicks just like the corresponding Python hitboxes.
        MouseDown += (_, e) => e.Handled = true;
        MouseUp += (_, e) => e.Handled = true;
        Refresh();
    }

    public void Place(Rect selection, double screenWidth, double screenHeight)
    {
        var y = selection.Top >= Height + Gap ? selection.Top - Height - Gap
            : selection.Bottom + Height + Gap <= screenHeight ? selection.Bottom + Gap
            : Math.Clamp(selection.Top + Gap, 0, Math.Max(0, screenHeight - Height));
        SetLeft(this, Math.Clamp(selection.Left, 0, Math.Max(0, screenWidth - Width)));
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
            entry.Button.BorderBrush = selected ? IconInk : BorderInk;
            entry.Button.Background = selected ? SelectedFill : ButtonFill;
            AutomationProperties.SetItemStatus(entry.Button, selected ? "Selected" : "");
        }
    }

    private void Add(string name, ImageSource source, Action activate, Func<bool>? selected = null,
        Func<bool>? enabled = null)
    {
        var icon = new Image { Source = source, Width = ButtonSize, Height = ButtonSize };
        var button = new Button
        {
            Width = ButtonSize, Height = ButtonSize, Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), Content = icon, Template = Template,
            Padding = new Thickness(0)
        };
        var slot = new Border { Width = ButtonSize, Height = ButtonSize, Background = Brushes.Transparent, Child = button };
        button.Click += (_, _) => activate();
        button.MouseEnter += (_, _) => icon.Effect = HoverGlow;
        button.MouseLeave += (_, _) => icon.Effect = null;
        AutomationProperties.SetName(button, name);
        entries.Add(new Entry(slot, button, icon, selected, enabled));
        Children.Add(slot);
    }

    private static ControlTemplate CreateTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "Chrome";
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(MarginProperty, new Thickness(-1));
        border.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Brushes.White, "Chrome"));
        template.Triggers.Add(focus);
        return template;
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

    internal static string ToolKey(Tool tool) => tool == Tool.DoubleArrow ? "double_arrow" : tool.ToString().ToLowerInvariant();

    internal static DrawingImage DrawTool(Tool tool) => Icon(drawing =>
    {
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
                drawing.DrawLine(pen, start, end);
                if (tool != Tool.Line) AnnotationInk.ArrowHead(drawing, IconInk, start, end, 10);
                if (tool == Tool.DoubleArrow) AnnotationInk.ArrowHead(drawing, IconInk, end, start, 10);
                break;
            case Tool.Rectangle:
                drawing.DrawRectangle(null, AnnotationInk.Stroke(IconInk, 2), new Rect(8, 9, 18, 16));
                break;
            case Tool.Cross:
            case Tool.Repair:
                AnnotationInk.Stamp(drawing, tool, center, tool == Tool.Cross ? 16 : 28, pen);
                break;
            case Tool.Text:
            case Tool.Question:
                var text = new FormattedText(tool == Tool.Text ? "T" : "?",
                    System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    22, IconInk, 1);
                drawing.DrawText(text, center - new Vector(text.Width / 2, text.Height / 2));
                break;
        }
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
