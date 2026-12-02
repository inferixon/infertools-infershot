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
using System.Windows.Media.Imaging;

namespace Infershot;

internal sealed partial class SelectionWindow : Window
{
    private const int Minimum = 8;
    private const int HandleHit = 10;
    private const int HandleRadius = 4;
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
    private enum Drag { None = 0, North = 1, South = 2, West = 4, East = 8, New = 16, Move = 32, Text = 64, Mark = 128 }

    private readonly DesktopCapture desktop;
    private readonly CaptureSettings settings;
    private readonly Action<string> trace;
    private readonly Canvas surface;
    private readonly DrawingVisual chrome = new();
    private readonly AnnotationToolbar toolbar;
    private readonly AnnotationHistory history;
    private readonly Typeface typeface;
    private readonly Dictionary<string, BitmapSource> emojiArtwork = new(StringComparer.Ordinal);
    private Canvas? editorChrome;
    private TextBlock? editorLanguage;
    private TextBox? editor;
    private Point editorOrigin;
    private Rect selection = Rect.Empty;
    private Rect selectionMonitor = Rect.Empty;
    private Rect initial;
    private Rect textDraft = Rect.Empty;
    private Point anchor;
    private Drag drag;
    private bool saving;
    private bool closeAfterSave;
    private double dpi = 1;

    public SelectionWindow(DesktopCapture desktop, CaptureSettings settings, Action<string> trace)
    {
        this.desktop = desktop;
        this.settings = settings;
        this.trace = trace;
        history = new AnnotationHistory(settings.Markup.HistoryLimit);
        ink = settings.Markup.Colors.FirstOrDefault() ?? DefaultInk;
        width = settings.Markup.Width;
        strokePen = AnnotationInk.Stroke(ink, width);
        inkPen = FrozenPen(ink, 1);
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
        toolbar = new AnnotationToolbar(settings.Markup, settings.Toolbar, () => activeTool, () => colorIndex, () => width,
            SelectTool, SelectColor, SelectWidth, () => NavigateHistory(false), () => NavigateHistory(true),
            ClearAnnotations, () => history.CanUndo || draft is not null, () => history.CanRedo);
        surface.Children.Add(toolbar);
        Content = surface;
        Cursor = Cursors.Cross;

        SourceInitialized += (_, _) => PositionWindow();
        Loaded += (_, _) => { PositionWindow(); FocusOverlay(); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PositionWindow);
        PreviewKeyDown += OnKey;
        surface.MouseDown += OnDown;
        surface.MouseMove += OnMove;
        surface.MouseUp += OnUp;
        surface.LostMouseCapture += (_, _) =>
        {
            if (shapeButton is not null) shapeButton = null;
            if (drag == Drag.None) return;
            if (drag == Drag.Mark) ClearDraft();
            drag = Drag.None;
            textDraft = Rect.Empty;
            toolbar.Refresh();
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
        if (!Activate()) Native.FocusWindow(new WindowInteropHelper(this).Handle);
        Keyboard.Focus(this);
    }

    public void Resume()
    {
        Show();
        FocusOverlay();
        if (editor is not null) Keyboard.Focus(editor);
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (saving || editor is not null || drag != Drag.None || shapeButton is not null) return;
        var point = Pointer(e);
        if (TryBeginMark(point, e.ChangedButton)) { e.Handled = true; return; }
        if (e.ChangedButton != MouseButton.Left) return;
        var mode = HitTest(point);
        if (mode == Drag.New)
        {
            var desktopBounds = desktop.Bounds;
            var monitor = Native.MonitorAtPoint(desktopBounds.X + (int)point.X, desktopBounds.Y + (int)point.Y);
            var local = new Rect(monitor.X - desktopBounds.X, monitor.Y - desktopBounds.Y, monitor.Width, monitor.Height);
            local.Intersect(new Rect(0, 0, surface.Width, surface.Height));
            if (local.IsEmpty || local.Width < Minimum || local.Height < Minimum) return;
            selectionMonitor = local;
            point = ClampToMonitor(point);
        }
        anchor = point;
        initial = selection;
        drag = mode;
        if (drag == Drag.Move && tool == Tool.Text) drag = Drag.Text;
        if (drag == Drag.New) selection = new Rect(anchor, anchor);
        surface.CaptureMouse();
        e.Handled = true;
        Draw();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (saving || editor is not null) return;
        var point = Pointer(e);
        if (draft is not null) UpdateMark(point);
        else if (drag != Drag.None) UpdateDrag(point);
        else
        {
            var mode = HitTest(point);
            Cursor = mode switch
            {
                Drag.Move => tool == Tool.None ? Cursors.SizeAll : Cursors.Cross,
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
        var point = Pointer(e);
        if (TryEndMark(point, e.ChangedButton)) { e.Handled = true; return; }
        if (drag == Drag.None || e.ChangedButton != MouseButton.Left) return;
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
        if (!HasSelection || !selectionMonitor.Contains(point) ||
            point.X == selectionMonitor.Right || point.Y == selectionMonitor.Bottom) return Drag.New;
        foreach (var (mode, x, y) in Handles)
        {
            var center = HandleAt(x, y);
            if (Math.Abs(point.X - center.X) <= HandleHit && Math.Abs(point.Y - center.Y) <= HandleHit)
                return mode;
        }
        return selection.Contains(point) ? Drag.Move : Drag.New;
    }

    private Point HandleAt(double x, double y) =>
        new(Math.Clamp(Math.Floor(selection.X + selection.Width * x),
                selectionMonitor.Left + HandleRadius, selectionMonitor.Right - HandleRadius),
            Math.Clamp(Math.Floor(selection.Y + selection.Height * y),
                selectionMonitor.Top + HandleRadius, selectionMonitor.Bottom - HandleRadius));

    private Point ClampToMonitor(Point point) =>
        // The pointer stops on the last pixel. Include that pixel in the capture.
        new(point.X >= selectionMonitor.Right - 1 ? selectionMonitor.Right : Math.Max(point.X, selectionMonitor.Left),
            point.Y >= selectionMonitor.Bottom - 1 ? selectionMonitor.Bottom : Math.Max(point.Y, selectionMonitor.Top));

    private void UpdateDrag(Point point)
    {
        point = ClampToMonitor(point);
        switch (drag)
        {
            case Drag.New:
                selection = new Rect(anchor, point);
                break;
            case Drag.Move:
                selection = new Rect(Math.Clamp(initial.X + point.X - anchor.X, selectionMonitor.Left, selectionMonitor.Right - initial.Width),
                    Math.Clamp(initial.Y + point.Y - anchor.Y, selectionMonitor.Top, selectionMonitor.Bottom - initial.Height),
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
            toolbar.Visibility = Visibility.Collapsed;
            return;
        }

        var (left, top, width, height) = (selection.X, selection.Y, selection.Width, selection.Height);
        drawing.DrawRectangle(Shade, null, new Rect(0, 0, surface.Width, top));
        drawing.DrawRectangle(Shade, null, new Rect(0, selection.Bottom, surface.Width, surface.Height - selection.Bottom));
        drawing.DrawRectangle(Shade, null, new Rect(0, top, left, height));
        drawing.DrawRectangle(Shade, null, new Rect(selection.Right, top, surface.Width - selection.Right, height));
        drawing.PushClip(new RectangleGeometry(selection));
        drawing.DrawDrawing(history.Scene);
        drawing.DrawDrawing(preview);
        drawing.Pop();
        drawing.PushClip(new RectangleGeometry(selectionMonitor));
        drawing.DrawRectangle(null, FramePen, selection);
        foreach (var (_, x, y) in Handles)
        {
            var center = HandleAt(x, y);
            drawing.DrawRectangle(Frame, null, new Rect(center.X - HandleRadius, center.Y - HandleRadius,
                HandleRadius * 2, HandleRadius * 2));
        }
        if (!textDraft.IsEmpty) drawing.DrawRectangle(null, inkPen, textDraft);
        drawing.Pop();
        toolbar.Place(selection, selectionMonitor);
    }

    private FormattedText LayoutText(string value, double fontPixels) =>
        new(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            typeface, fontPixels, ink, 1);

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
            Cursor = Cursors.IBeam,
            Foreground = ink,
            CaretBrush = ink,
            FontFamily = settings.Font,
            FontSize = font,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Template = new ControlTemplate(typeof(TextBox)) { VisualTree = host }
        };
        var preview = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
        var content = new Grid { ClipToBounds = true };
        content.Children.Add(input);
        content.Children.Add(new VisualHost(preview) { IsHitTestVisible = false });
        var frame = new Border
        {
            Child = content,
            BorderBrush = ink,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 3, 4, 3),
            Background = Brushes.Transparent,
            MinHeight = Math.Ceiling(LayoutText("Ag", font).Height) + 8
        };
        var language = new TextBlock
        {
            FontFamily = UiTypography.Font,
            FontSize = 11 * dpi,
            Foreground = GalleryButton.Brush("#eef4fb"),
            Background = GalleryButton.Brush("#1d2631"),
            Padding = new Thickness(5, 2, 5, 2),
            IsHitTestVisible = false
        };
        var chrome = new Canvas();
        chrome.Children.Add(frame);
        chrome.Children.Add(language);
        editor = input;
        editorChrome = chrome;
        editorLanguage = language;
        var languages = InputLanguageManager.Current;
        languages.InputLanguageChanged += OnEditorLanguageChanged;
        SetEditorLanguage(languages.CurrentInputLanguage);
        AnnotationText? text = null;
        void DrawPreview()
        {
            if (!input.IsLoaded) return;
            using var drawing = preview.RenderOpen();
            if (text?.HasEmoji != true || input.Template.FindName("PART_ContentHost", input) is not
                ScrollViewer { Content: FrameworkElement textView }) return;
            var position = textView.TranslatePoint(default, input);
            position.Offset(-input.HorizontalOffset, -input.VerticalOffset);
            text.Draw(drawing, position);
        }
        void Measure()
        {
            frame.Width = Math.Min(Math.Max(minimumWidth, Math.Ceiling(text!.Layout.WidthIncludingTrailingWhitespace) + 14),
                Math.Max(20, surface.Width - origin.X + 5));
            frame.MaxHeight = Math.Max(frame.MinHeight, surface.Height - origin.Y + 4);
            language.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(language, Math.Max(0, frame.Width - language.DesiredSize.Width));
            Canvas.SetTop(language, origin.Y >= language.DesiredSize.Height + 6 ? -language.DesiredSize.Height - 2 : 0);
        }
        void RefreshText()
        {
            var hadEmoji = text?.HasEmoji == true;
            var value = input.Text.Length == 0 ? " " : input.Text;
            text = new AnnotationText(value, LayoutText(value, font), emojiArtwork);
            if (hadEmoji != text.HasEmoji)
            {
                // Keep the native document and caret while painting the same layout used for export.
                input.Foreground = text.HasEmoji ? Brushes.Transparent : ink;
                if (text.HasEmoji) input.SelectionTextBrush = Brushes.Transparent;
                else input.ClearValue(TextBox.SelectionTextBrushProperty);
            }
            Measure();
            if (hadEmoji || text.HasEmoji)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, DrawPreview);
        }
        input.TextChanged += (_, _) => RefreshText();
        input.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) =>
        {
            if (text?.HasEmoji == true) DrawPreview();
        }));
        AutomationProperties.SetName(input, "Annotation text");
        Canvas.SetLeft(chrome, origin.X - 5);
        Canvas.SetTop(chrome, origin.Y - 4);
        surface.Children.Add(chrome);
        language.SizeChanged += (_, _) => Measure();
        RefreshText();
        Keyboard.Focus(input);
        trace(FormattableString.Invariant($"editor {origin}; focused {input.IsKeyboardFocused}; {font:F1} px"));
    }

    private void OnEditorLanguageChanged(object sender, InputLanguageEventArgs e) => SetEditorLanguage(e.NewLanguage);

    private void SetEditorLanguage(CultureInfo culture)
    {
        var iso = culture.TwoLetterISOLanguageName;
        editorLanguage!.Text = iso == "uk" ? "UA" : iso.ToUpperInvariant();
    }

    private void EndEditor(bool commit)
    {
        if (editor is null) return;
        var text = editor.Text.Trim();
        if (commit && text.Length != 0)
        {
            history.Add(TextNote.Rasterize(editorOrigin, new AnnotationText(text, LayoutText(text, editor.FontSize), emojiArtwork),
                new Rect(0, 0, surface.Width, surface.Height)));
            trace($"text committed {text.Length} chars, {editor.FontSize:F1} px, {editor.FontFamily.Source}");
        }
        InputLanguageManager.Current.InputLanguageChanged -= OnEditorLanguageChanged;
        surface.Children.Remove(editorChrome!);
        editor = null;
        editorChrome = null;
        editorLanguage = null;
        Keyboard.Focus(this);
        toolbar.Refresh();
        Draw();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (saving) { e.Handled = true; return; }
        if (settings.Cancel.Matches(e))
        {
            e.Handled = true;
            if (DiscardPending() || tool != Tool.None)
            {
                activeTool = null;
                Cursor = Cursors.Cross;
                toolbar.Refresh();
                Draw();
            }
            else Close();
        }
        else if (settings.Markup.Undo.Matches(e) || settings.Markup.Redo.Matches(e))
        {
            e.Handled = true;
            NavigateHistory(!settings.Markup.Undo.Matches(e));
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

    public void CloseForHelp()
    {
        if (saving) closeAfterSave = true;
        else Close();
    }

    private async void SaveAsync()
    {
        saving = true;
        var saved = false;
        try
        {
            var started = Stopwatch.GetTimestamp();
            var rect = new Int32Rect((int)selection.X, (int)selection.Y, (int)selection.Width, (int)selection.Height);
            var result = CaptureOutput.Render(desktop.Image, rect, history.Scene);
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
            saved = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                       ArgumentException or InvalidOperationException or ExternalException or OverflowException)
        {
            trace($"save failed {error.Message}");
            MessageBox.Show(this, error.Message, "InferShot", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            saving = false;
            if (saved || closeAfterSave) Close();
        }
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
