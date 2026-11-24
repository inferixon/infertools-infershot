using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Infershot;

internal sealed class SelectionWindow : Window
{
    private const int Minimum = 8;
    private const int HandleHit = 10;
    private const int ToolSize = 34;
    private static readonly Brush ToolInk = FrozenBrush(255, 206, 217, 230);
    private static readonly Brush Frame = FrozenBrush(255, 0, 212, 255);
    private static readonly Brush Shade = FrozenBrush(133, 0, 0, 0);
    private static readonly Pen FramePen = FrozenPen(Frame, 2);
    private static readonly (Drag Mode, double X, double Y)[] Handles =
    [
        (Drag.North | Drag.West, 0, 0), (Drag.North, .5, 0), (Drag.North | Drag.East, 1, 0),
        (Drag.East, 1, .5),
        (Drag.South | Drag.East, 1, 1), (Drag.South, .5, 1), (Drag.South | Drag.West, 0, 1),
        (Drag.West, 0, .5)
    ];

    [Flags]
    private enum Drag { None = 0, North = 1, South = 2, West = 4, East = 8, New = 16, Move = 32, Text = 64 }

    private readonly DesktopCapture desktop;
    private readonly CaptureSettings settings;
    private readonly Action<string> trace;
    private readonly Canvas surface;
    private readonly DrawingVisual chrome = new();
    private readonly Button textButton;
    private readonly Pen inkPen;
    private readonly List<TextNote> notes = [];
    private readonly Typeface typeface;
    private Border? editorFrame;
    private TextBox? editor;
    private Point editorOrigin;
    private Rect selection = Rect.Empty;
    private Rect initial;
    private Rect textDraft = Rect.Empty;
    private Point anchor;
    private Drag drag;
    private bool textMode;
    private bool saving;
    private double dpi = 1;

    public SelectionWindow(DesktopCapture desktop, CaptureSettings settings, Action<string> trace)
    {
        this.desktop = desktop;
        this.settings = settings;
        this.trace = trace;
        inkPen = FrozenPen(settings.Ink, 1);
        typeface = new Typeface(settings.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        Title = "InferShot Capture";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Manual;
        Width = desktop.Bounds.Width;
        Height = desktop.Bounds.Height;
        Left = desktop.Bounds.X;
        Top = desktop.Bounds.Y;
        Background = Brushes.Black;
        UseLayoutRounding = false;
        surface = new Canvas
        {
            Width = desktop.Bounds.Width, Height = desktop.Bounds.Height,
            ClipToBounds = true, Background = Brushes.Transparent
        };
        TextOptions.SetTextRenderingMode(surface, TextRenderingMode.Grayscale);
        RenderOptions.SetBitmapScalingMode(surface, BitmapScalingMode.NearestNeighbor);
        surface.Children.Add(new Image
        {
            Source = desktop.Image, Width = surface.Width, Height = surface.Height, IsHitTestVisible = false
        });
        surface.Children.Add(new VisualHost(chrome) { IsHitTestVisible = false });
        textButton = CreateTextButton();
        surface.Children.Add(textButton);
        Content = surface;
        Cursor = Cursors.Cross;

        SourceInitialized += (_, _) => PositionWindow();
        Loaded += (_, _) => { PositionWindow(); FocusOverlay(); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PositionWindow);
        PreviewKeyDown += OnKey;
        surface.MouseLeftButtonDown += OnDown;
        surface.MouseMove += OnMove;
        surface.MouseLeftButtonUp += OnUp;
        surface.LostMouseCapture += (_, _) =>
        {
            if (drag == Drag.None) return;
            drag = Drag.None;
            textDraft = Rect.Empty;
            Draw();
        };
        Draw();
    }

    private void PositionWindow()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var view = VisualTreeHelper.GetDpi(this);
        dpi = view.DpiScaleY;
        if (surface.LayoutTransform is not ScaleTransform scale ||
            scale.ScaleX != 1 / view.DpiScaleX || scale.ScaleY != 1 / view.DpiScaleY)
        {
            scale = new ScaleTransform(1 / view.DpiScaleX, 1 / view.DpiScaleY);
            scale.Freeze();
            surface.LayoutTransform = scale;
        }
        var bounds = desktop.Bounds;
        if (!Native.SetWindowPos(hwnd, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0014))
            throw new Win32Exception();
    }

    private void FocusOverlay()
    {
        if (!Activate())
        {
            // The hook consumes PrintScreen before Windows can give this process
            // a foreground activation grant. Borrow the current input queue only
            // for the focus transition, then detach immediately.
            var caller = Native.GetCurrentThreadId();
            var other = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), 0);
            if (other != 0 && other != caller && Native.AttachThreadInput(caller, other, true))
            {
                try { Native.SetForegroundWindow(new WindowInteropHelper(this).Handle); }
                finally { Native.AttachThreadInput(caller, other, false); }
            }
        }
        Keyboard.Focus(this);
    }

    private Button CreateTextButton()
    {
        var glyph = new FrameworkElementFactory(typeof(ContentPresenter));
        glyph.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        glyph.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        chrome.AppendChild(glyph);
        var button = new Button
        {
            Content = "T",
            FontFamily = new FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 20,
            Width = ToolSize,
            Height = ToolSize,
            Foreground = ToolInk,
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = chrome }
        };
        var glow = new DropShadowEffect { Color = Colors.White, BlurRadius = 12, ShadowDepth = 0, Opacity = .7 };
        glow.Freeze();
        button.MouseEnter += (_, _) => button.Effect = glow;
        button.MouseLeave += (_, _) => button.Effect = null;
        button.Click += (_, _) =>
        {
            if (saving || editor is not null) return;
            textMode = !textMode;
            button.Foreground = textMode ? Frame : ToolInk;
            trace($"text tool {textMode}");
        };
        AutomationProperties.SetName(button, "Text annotation");
        return button;
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (saving || editor is not null) return;
        anchor = Pointer(e);
        initial = selection;
        drag = HitTest(anchor);
        if (drag == Drag.Move && textMode) drag = Drag.Text;
        if (drag == Drag.New) selection = new Rect(anchor, anchor);
        surface.CaptureMouse();
        e.Handled = true;
        Draw();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (saving || editor is not null) return;
        var point = Pointer(e);
        if (drag != Drag.None) UpdateDrag(point);
        else
        {
            var mode = HitTest(point);
            Cursor = mode switch
            {
                Drag.Move => textMode ? Cursors.IBeam : Cursors.SizeAll,
                Drag.North or Drag.South => Cursors.SizeNS,
                Drag.West or Drag.East => Cursors.SizeWE,
                (Drag.North | Drag.West) or (Drag.South | Drag.East) => Cursors.SizeNWSE,
                (Drag.North | Drag.East) or (Drag.South | Drag.West) => Cursors.SizeNESW,
                _ => Cursors.Cross
            };
        }
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (drag == Drag.None) return;
        var point = Pointer(e);
        UpdateDrag(point);
        var mode = drag;
        drag = Drag.None;
        surface.ReleaseMouseCapture();
        if (mode == Drag.Text)
        {
            var rect = textDraft;
            textDraft = Rect.Empty;
            var dragged = Math.Max(rect.Width, rect.Height) >= 4;
            StartEditor(dragged ? rect.TopLeft : anchor, dragged ? rect : Rect.Empty);
        }
        else if (!HasSelection) selection = Rect.Empty;
        trace($"gesture {mode}: {anchor} to {point}; selection {selection}");
        Draw();
        e.Handled = true;
    }

    private bool HasSelection => !selection.IsEmpty && selection.Width >= Minimum && selection.Height >= Minimum;

    private Point Pointer(MouseEventArgs e)
    {
        var point = e.GetPosition(surface);
        return new Point(Math.Clamp(Math.Round(point.X), 0, surface.Width),
            Math.Clamp(Math.Round(point.Y), 0, surface.Height));
    }

    private Drag HitTest(Point point)
    {
        if (!HasSelection) return Drag.New;
        foreach (var (mode, x, y) in Handles)
        {
            var center = HandleAt(x, y);
            if (Math.Abs(point.X - center.X) <= HandleHit && Math.Abs(point.Y - center.Y) <= HandleHit)
                return mode;
        }
        return selection.Contains(point) ? Drag.Move : Drag.New;
    }

    private Point HandleAt(double x, double y) =>
        new(Math.Floor(selection.X + selection.Width * x), Math.Floor(selection.Y + selection.Height * y));

    private void UpdateDrag(Point point)
    {
        switch (drag)
        {
            case Drag.New:
                selection = new Rect(anchor, point);
                break;
            case Drag.Move:
                selection = new Rect(Math.Clamp(initial.X + point.X - anchor.X, 0, surface.Width - initial.Width),
                    Math.Clamp(initial.Y + point.Y - anchor.Y, 0, surface.Height - initial.Height),
                    initial.Width, initial.Height);
                break;
            case Drag.Text:
                textDraft = new Rect(anchor, new Point(Math.Clamp(point.X, initial.Left, initial.Right),
                    Math.Clamp(point.Y, initial.Top, initial.Bottom)));
                break;
            default:
                var left = (drag & Drag.West) != 0 ? Math.Min(point.X, initial.Right - Minimum) : initial.Left;
                var top = (drag & Drag.North) != 0 ? Math.Min(point.Y, initial.Bottom - Minimum) : initial.Top;
                var right = (drag & Drag.East) != 0 ? Math.Max(point.X, initial.Left + Minimum) : initial.Right;
                var bottom = (drag & Drag.South) != 0 ? Math.Max(point.Y, initial.Top + Minimum) : initial.Bottom;
                selection = new Rect(new Point(left, top), new Point(right, bottom));
                break;
        }
        Draw();
    }

    private void Draw()
    {
        using var drawing = chrome.RenderOpen();
        if (!HasSelection)
        {
            drawing.DrawRectangle(Shade, null, new Rect(0, 0, surface.Width, surface.Height));
            textButton.Visibility = Visibility.Collapsed;
            return;
        }

        var (left, top, width, height) = (selection.X, selection.Y, selection.Width, selection.Height);
        drawing.DrawRectangle(Shade, null, new Rect(0, 0, surface.Width, top));
        drawing.DrawRectangle(Shade, null, new Rect(0, selection.Bottom, surface.Width, surface.Height - selection.Bottom));
        drawing.DrawRectangle(Shade, null, new Rect(0, top, left, height));
        drawing.DrawRectangle(Shade, null, new Rect(selection.Right, top, surface.Width - selection.Right, height));
        drawing.PushClip(new RectangleGeometry(selection));
        foreach (var note in notes) drawing.DrawImage(note.Ink, note.Bounds);
        drawing.Pop();
        drawing.DrawRectangle(null, FramePen, selection);
        foreach (var (_, x, y) in Handles)
        {
            var center = HandleAt(x, y);
            drawing.DrawRectangle(Frame, null, new Rect(center.X - 4, center.Y - 4, 8, 8));
        }
        if (!textDraft.IsEmpty) drawing.DrawRectangle(null, inkPen, textDraft);
        var toolY = top >= ToolSize + 8 ? top - ToolSize - 8
            : selection.Bottom + ToolSize + 8 <= surface.Height ? selection.Bottom + 8
            : Math.Min(top + 8, surface.Height - ToolSize);
        Canvas.SetLeft(textButton, Math.Min(left, surface.Width - ToolSize));
        Canvas.SetTop(textButton, toolY);
        textButton.Visibility = Visibility.Visible;
    }

    private FormattedText LayoutText(string value, double fontPixels) =>
        new(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            typeface, fontPixels, settings.Ink, 1);

    private void StartEditor(Point origin, Rect box)
    {
        var font = settings.FontPoints * (96.0 / 72) * dpi;
        if (!box.IsEmpty && box.Height >= 4)
        {
            var lineHeight = LayoutText("Ag", font).Height;
            font *= Math.Clamp((box.Height - 10) / lineHeight, 8 / settings.FontPoints, 96 / settings.FontPoints);
        }
        var minimumWidth = Math.Max(160, box.IsEmpty ? 0 : box.Width);
        editorOrigin = origin;
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        var input = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Background = Brushes.Transparent,
            Foreground = settings.Ink,
            CaretBrush = settings.Ink,
            FontFamily = settings.Font,
            FontSize = font,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Template = new ControlTemplate(typeof(TextBox)) { VisualTree = host }
        };
        var frame = new Border
        {
            Child = input,
            BorderBrush = settings.Ink,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 3, 4, 3),
            Background = Brushes.Transparent,
            MinHeight = Math.Ceiling(LayoutText("Ag", font).Height) + 8
        };
        editor = input;
        editorFrame = frame;
        void Measure()
        {
            var text = LayoutText(input.Text.Length == 0 ? " " : input.Text, font);
            frame.Width = Math.Min(Math.Max(minimumWidth, Math.Ceiling(text.WidthIncludingTrailingWhitespace) + 14),
                Math.Max(20, surface.Width - origin.X + 5));
            frame.MaxHeight = Math.Max(frame.MinHeight, surface.Height - origin.Y + 4);
        }
        input.TextChanged += (_, _) => Measure();
        AutomationProperties.SetName(input, "Annotation text");
        Canvas.SetLeft(frame, origin.X - 5);
        Canvas.SetTop(frame, origin.Y - 4);
        surface.Children.Add(frame);
        Measure();
        Keyboard.Focus(input);
        trace(FormattableString.Invariant($"editor {origin}; focused {input.IsKeyboardFocused}; {font:F1} px"));
    }

    private void EndEditor(bool commit)
    {
        if (editor is null) return;
        var text = editor.Text.Trim();
        if (commit && text.Length != 0)
        {
            notes.Add(TextNote.Rasterize(editorOrigin, LayoutText(text, editor.FontSize),
                new Rect(0, 0, surface.Width, surface.Height)));
            trace($"text committed {text.Length} chars, {editor.FontSize:F1} px");
        }
        surface.Children.Remove(editorFrame!);
        editor = null;
        editorFrame = null;
        Keyboard.Focus(this);
        Draw();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (saving) { e.Handled = true; return; }
        if (settings.Cancel.Matches(e))
        {
            e.Handled = true;
            if (editor is not null) { EndEditor(false); SetSelectionTool(); }
            else if (drag != Drag.None || textMode)
            {
                drag = Drag.None;
                textDraft = Rect.Empty;
                surface.ReleaseMouseCapture();
                SetSelectionTool();
                Draw();
            }
            else Close();
        }
        else if (editor is not null)
        {
            if (e.Key == Key.Return && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                EndEditor(true);
            }
        }
        else if (settings.Save.Matches(e))
        {
            e.Handled = true;
            if (HasSelection && drag == Drag.None) SaveAsync();
        }
    }

    private void SetSelectionTool()
    {
        textMode = false;
        textButton.Foreground = ToolInk;
        Cursor = Cursors.Cross;
    }

    private async void SaveAsync()
    {
        saving = true;
        try
        {
            var started = Stopwatch.GetTimestamp();
            var rect = new Int32Rect((int)selection.X, (int)selection.Y, (int)selection.Width, (int)selection.Height);
            var result = CaptureOutput.Render(desktop.Image, rect, notes);
            var path = await Task.Run(() => CaptureOutput.Save(result, settings));
            trace($"saved {rect.Width}x{rect.Height} {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms {path}");
            if (settings.Copy)
            {
                try
                {
                    await CaptureOutput.CopyAsync(result);
                    trace($"clipboard {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms");
                }
                catch (ExternalException error)
                {
                    trace($"clipboard failed {error.ErrorCode:X8}");
                    MessageBox.Show(this, $"Capture saved to {path}. Clipboard is unavailable.",
                        "InferShot", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            Close();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                       ArgumentException or InvalidOperationException or ExternalException or OverflowException)
        {
            trace($"save failed {error.Message}");
            MessageBox.Show(this, error.Message, "InferShot", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { saving = false; }
    }

    private static Brush FrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    private sealed class VisualHost : FrameworkElement
    {
        private readonly Visual visual;
        public VisualHost(Visual visual)
        {
            this.visual = visual;
            AddVisualChild(visual);
        }
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) =>
            index == 0 ? visual : throw new ArgumentOutOfRangeException(nameof(index));
    }
}
