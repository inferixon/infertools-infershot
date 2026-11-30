using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Infershot;

internal sealed class GalleryWindow : Window
{
    private static readonly Brush Shell = GalleryButton.Brush("#171a21");
    private static readonly Brush Edge = GalleryButton.Brush("#505967");
    private static readonly Brush SelectedEdge = GalleryButton.Brush("#9cbad4");
    private static readonly Brush Muted = GalleryButton.Brush("#9ca8b8");
    private const int BodyChromeHeight = 30 + 2 * AnnotationToolbar.ButtonSize;
    // The tile border indicates selection. WPF's focus visual handles keyboard navigation.
    private static readonly ControlTemplate TileSkin = GalleryButton.ButtonSkin();

    private readonly CaptureSettings settings;
    private readonly string configPath;
    private readonly Int32Rect workArea;
    private readonly Action<string> trace;
    private readonly HashSet<string> selected;
    private readonly StackPanel layout = new();
    private readonly ContentControl cards = new();
    private readonly StackPanel pagination;
    private readonly GalleryButton selectAll;
    private readonly GalleryButton viewMode;
    private readonly GalleryButton copySheet;
    private readonly GalleryButton archive;
    private readonly GalleryButton trash;
    private readonly GalleryButton previous;
    private readonly GalleryButton next;
    private readonly DispatcherTimer copiedTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private GalleryScan scan;
    private GalleryOptions filters;
    private GalleryItem[] visible = [];
    private int page;
    private bool manualPosition;
    private bool ready;
    private string? status;

    public static int TileSize(Int32Rect area, int headerPixels = WindowBrand.HeaderHeight) =>
        Math.Max(1, Math.Min(336, Math.Min(area.Width - 56, area.Height - BodyChromeHeight - headerPixels)));
    public bool Busy { get; private set; }
    private int HeaderPixels => (int)Math.Ceiling(WindowBrand.HeaderHeight * VisualTreeHelper.GetDpi(this).DpiScaleY);

    public GalleryWindow(CaptureSettings settings, string configPath, Int32Rect workArea, GalleryScan scan,
        HashSet<string> selected, Action<string> trace)
    {
        this.settings = settings;
        this.configPath = configPath;
        this.workArea = workArea;
        this.scan = scan;
        this.selected = selected;
        this.trace = trace;
        filters = settings.Gallery;
        if (!scan.Items.Any(item => filters.Includes(item.File.IsSheet)))
            filters = filters with { ShowSheets = !filters.ShowSheets };

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Shell;
        FontFamily = UiTypography.Font;
        var windowContent = new DockPanel();
        Content = windowContent;

        var close = WindowBrand.CreateCloseButton(this);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Center;
        close.Margin = new Thickness(0, 0, 2, 0);
        var header = new Grid { Background = Brushes.Transparent };
        var heading = WindowBrand.Header(WindowBrand.ManagerTitle, GalleryButton.Brush("#eef2f7"));
        heading.Margin = new Thickness(8, 0, 30, 0);
        header.Children.Add(heading);
        header.Children.Add(close);
        Vector? dragOffset = null;
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (Busy || !Native.GetCursorPos(out var pointer)) return;
            dragOffset = new Point(pointer.X, pointer.Y) - PointToScreen(new Point());
            header.CaptureMouse();
            e.Handled = true;
        };
        void MoveHeader()
        {
            if (dragOffset is not { } offset || !Native.GetCursorPos(out var pointer)) return;
            manualPosition = true;
            Native.SetWindowPos(new WindowInteropHelper(this).Handle, 0,
                (int)(pointer.X - offset.X), (int)(pointer.Y - offset.Y), 0, 0, 0x0015);
        }
        header.MouseMove += (_, _) => MoveHeader();
        header.MouseLeftButtonUp += (_, _) => { MoveHeader(); header.ReleaseMouseCapture(); };
        header.LostMouseCapture += (_, _) => dragOffset = null;
        DockPanel.SetDock(header, Dock.Top);
        windowContent.Children.Add(header);
        windowContent.Children.Add(layout);

        cards.Margin = new Thickness(8, 0, 8, 8);
        layout.Children.Add(cards);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 8, 6)
        };
        selectAll = Add(actions, "none", "Select all", ToggleSelection);
        viewMode = Add(actions, "screenshots", "Show sheets", ToggleViewMode);
        copySheet = Add(actions, "copy", "Copy sheet", CopySheet, gap: 15);
        archive = Add(actions, "archive", "Save ZIP archive", SaveArchive);
        trash = Add(actions, "trash", "Delete images", DeleteSelection);
        pagination = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(8, 0, 8, 6)
        };
        previous = Add(pagination, "previous", "Previous screenshots", () => ChangePage(-1));
        next = Add(pagination, "next", "Next screenshots", () => ChangePage(1));
        layout.Children.Add(pagination);
        layout.Children.Add(actions);

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(hwnd, 0, workArea.X + workArea.Width / 2, workArea.Y + workArea.Height / 2,
                0, 0, 0x0015);
            ApplyPixelScale();
        };
        Loaded += (_, _) =>
        {
            ready = true;
            ApplyPixelScale();
            Center();
            if (!Activate()) Native.FocusWindow(new WindowInteropHelper(this).Handle);
            trace($"gallery shown {scan.Items.Count}");
        };
        SizeChanged += (_, _) => { if (ready) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Center); };
        ContentRendered += (_, _) => Center();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(ApplyPixelScale);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Busy || e.OriginalSource is TextBox) return;
            Close();
            e.Handled = true;
        };
        Closing += (_, e) => e.Cancel = Busy;
        Closed += (_, _) => copiedTimer.Stop();
        copiedTimer.Tick += (_, _) => SetCopied(false);
        RefreshItems();
    }

    private void ApplyPixelScale()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        if (layout.LayoutTransform is not ScaleTransform scale ||
            scale.ScaleX != 1 / dpi.DpiScaleX || scale.ScaleY != 1 / dpi.DpiScaleY)
            layout.LayoutTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
    }

    private void Center()
    {
        if (manualPosition || !IsVisible) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!Native.GetWindowRect(hwnd, out var bounds)) return;
        var x = workArea.X + (workArea.Width - (bounds.Right - bounds.Left)) / 2;
        var y = workArea.Y + (workArea.Height - (bounds.Bottom - bounds.Top)) / 2;
        if (bounds.Left != x || bounds.Top != y)
            Native.SetWindowPos(hwnd, 0, x, y, 0, 0, 0x0015);
    }

    private static GalleryButton Add(Panel parent, string icon, string name, Action action, int gap = 3)
    {
        var button = new GalleryButton(icon, name, action, size: AnnotationToolbar.ButtonSize)
        {
            Margin = new Thickness(gap, 0, 3, 0)
        };
        parent.Children.Add(button);
        return button;
    }

    private void RefreshItems()
    {
        selected.IntersectWith(scan.Items.Select(item => item.File.Path));
        visible = scan.Items.Where(item => filters.Includes(item.File.IsSheet)).ToArray();
        var size = TileSize(workArea, HeaderPixels);
        var columns = Math.Max(1, Math.Min(Math.Min(visible.Length, 6), (workArea.Width - 48) / (size + 8)));
        var rows = Math.Max(1, (workArea.Height - BodyChromeHeight - HeaderPixels) / (size + 8));
        var pageSize = columns * rows;
        var pages = Math.Max(1, (visible.Length + pageSize - 1) / pageSize);
        page = Math.Clamp(page, 0, pages - 1);
        pagination.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        previous.IsEnabled = page > 0;
        next.IsEnabled = page + 1 < pages;
        if (visible.Length == 0)
        {
            cards.Content = new TextBlock
            {
                Text = "No images match the active filters.", Foreground = Muted,
                FontSize = 14, Margin = new Thickness(8, 20, 8, 20)
            };
        }
        else
        {
            var batch = visible.Skip(page * pageSize).Take(pageSize).ToArray();
            var grid = new UniformGrid { Columns = Math.Min(columns, batch.Length) };
            foreach (var item in batch) grid.Children.Add(CreateTile(item, size));
            cards.Content = grid;
        }
        UpdateStatus();
    }

    private Grid CreateTile(GalleryItem item, int size)
    {
        var tile = new Grid { Width = size, Height = size, Margin = new Thickness(4), ClipToBounds = true };
        var image = item.Thumbnail;
        var button = new Button
        {
            Template = TileSkin, Background = Shell, BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
            Content = new Image { Source = image, Width = image.PixelWidth, Height = image.PixelHeight, Stretch = Stretch.Fill }
        };
        AutomationProperties.SetName(button, item.File.Name);
        void UpdateSelection()
        {
            var active = selected.Contains(item.File.Path);
            button.BorderBrush = active ? SelectedEdge : Edge;
            AutomationProperties.SetItemStatus(button, active ? "Selected" : "Unselected");
        }
        button.Click += (_, _) =>
        {
            if (Busy) return;
            if (!selected.Add(item.File.Path)) selected.Remove(item.File.Path);
            UpdateSelection();
            SetCopied(false);
            UpdateStatus();
        };
        UpdateSelection();
        tile.Children.Add(button);

        const int actionSize = 28;
        var header = new Grid
        {
            Height = actionSize, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, 2, 2, 0)
        };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(actionSize * 2) });
        header.Children.Add(CreateFilename(item));

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Background = Shell,
            Opacity = 0, IsHitTestVisible = false
        };
        actions.Children.Add(new GalleryButton("copy", $"Copy {item.File.Name}", () => CopyImage(item), actionSize));
        actions.Children.Add(new GalleryButton("trash", $"Delete {item.File.Name}", () => DeleteOne(item), actionSize));
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        tile.Children.Add(header);
        void Reveal()
        {
            var show = tile.IsMouseOver || tile.IsKeyboardFocusWithin;
            actions.Opacity = show ? 1 : 0;
            actions.IsHitTestVisible = show;
        }
        tile.MouseEnter += (_, _) => Reveal();
        tile.MouseLeave += (_, _) => Reveal();
        tile.IsKeyboardFocusWithinChanged += (_, _) => Reveal();
        return tile;
    }

    private Grid CreateFilename(GalleryItem item)
    {
        var row = new Grid { Margin = new Thickness(4, 2, 4, 2) };
        var title = new TextBlock
        {
            Text = item.File.Name, Foreground = Muted, Background = Shell, FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(4, 2, 4, 2), TextTrimming = TextTrimming.CharacterEllipsis
        };
        var input = new TextBox
        {
            Visibility = Visibility.Collapsed, Foreground = Brushes.White, Background = Shell, FontSize = 12,
            BorderBrush = SelectedEdge, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(input, "Rename capture");
        row.Children.Add(title);
        row.Children.Add(input);
        title.MouseEnter += (_, _) =>
        {
            title.Foreground = SelectedEdge;
            title.TextDecorations = TextDecorations.Underline;
        };
        title.MouseLeave += (_, _) =>
        {
            title.Foreground = Muted;
            title.TextDecorations = null;
        };
        title.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2 || Busy) return;
            e.Handled = true;
            input.Text = item.File.Name;
            title.Visibility = Visibility.Collapsed;
            input.Visibility = Visibility.Visible;
            input.Focus();
            input.Select(0, Path.GetFileNameWithoutExtension(item.File.Name).Length);
        };
        void Cancel()
        {
            input.Visibility = Visibility.Collapsed;
            title.Visibility = Visibility.Visible;
        }
        input.LostKeyboardFocus += (_, _) => Cancel();
        input.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Cancel();
            }
            if (e.Key != Key.Enter || Busy) return;
            e.Handled = true;
            var extension = Path.GetExtension(item.File.Name);
            var basename = input.Text.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                ? input.Text[..^extension.Length] : input.Text;
            Cancel();
            await RunAction(async () =>
            {
                var path = await Task.Run(() => GalleryStorage.Rename(item.File, basename));
                if (selected.Remove(item.File.Path)) selected.Add(path);
                await ReloadItems();
            }, "Rename capture", showError: true);
        };
        return row;
    }

    private void ChangePage(int delta)
    {
        if (Busy) return;
        page += delta;
        RefreshItems();
    }

    private void ToggleSelection()
    {
        if (Busy) return;
        var all = visible.All(item => selected.Contains(item.File.Path));
        foreach (var item in visible)
        {
            if (all) selected.Remove(item.File.Path);
            else selected.Add(item.File.Path);
        }
        SetCopied(false);
        RefreshItems();
    }

    private async void ToggleViewMode()
    {
        if (Busy || !viewMode.IsEnabled) return;
        var showSheets = !filters.ShowSheets;
        await RunAction(async () =>
        {
            await Task.Run(() => CaptureSettings.SaveGalleryMode(configPath, showSheets));
            filters = filters with { ShowSheets = showSheets };
            page = 0;
            SetCopied(false);
            RefreshItems();
        }, "Save gallery view", showError: true);
    }

    private GalleryItem[] Picked() => [.. visible.Where(item => selected.Contains(item.File.Path))];

    private void UpdateStatus(string? message = null)
    {
        status = message;
        var count = visible.Count(item => selected.Contains(item.File.Path));
        var all = visible.Length > 0 && count == visible.Length;
        selectAll.SetIcon(all ? "all" : "none", all ? "Clear selection" : "Select all");
        selectAll.IsEnabled = !Busy && visible.Length > 0;
        viewMode.SetIcon(filters.ShowSheets ? "sheets" : "screenshots",
            filters.ShowSheets ? "Showing sheets. Switch to screenshots" : "Showing screenshots. Switch to sheets");
        viewMode.IsEnabled = scan.Items.Any(item => !filters.Includes(item.File.IsSheet));
        copySheet.IsEnabled = archive.IsEnabled = !Busy && count > 0;
        trash.IsEnabled = !Busy && count > 0;
        trash.SetIcon("trash", "Delete selected images");
        Title = $"{WindowBrand.ManagerTitle} – " + (message ?? $"{count} selected / {visible.Length} captures");
    }

    private void SetCopied(bool copied)
    {
        copiedTimer.Stop();
        copySheet.SetIcon(copied ? "copied" : "copy", copied ? "Sheet copied" : "Copy sheet");
        if (copied) copiedTimer.Start();
    }

    private async void CopyImage(GalleryItem item)
    {
        if (Busy) return;
        await RunAction(async () =>
        {
            await CaptureOutput.CopyAsync(await Task.Run(item.FullImage));
            UpdateStatus("Copied image");
        }, "Copy image");
    }

    private async void CopySheet()
    {
        if (Busy) return;
        SetCopied(false);
        var items = Picked();
        if (items.Length == 0) { UpdateStatus("Choose at least one screenshot"); return; }
        await RunAction(async () =>
        {
            var (image, path) = await Task.Run(() =>
            {
                var sheet = GalleryStorage.BuildSheet(items);
                var output = CaptureOutput.Save(sheet, settings with { FilenameMask = "ScreenSheet-{nnn}" });
                return (sheet, output);
            });
            trace($"gallery saved sheet {path}");
            if (filters.ShowSheets) page = 0;
            await ReloadItems();
            try { await CaptureOutput.CopyAsync(image); }
            catch (System.Runtime.InteropServices.ExternalException error)
            {
                UpdateStatus($"Saved {Path.GetFileName(path)}. Clipboard failed: {error.Message}");
                return;
            }
            SetCopied(true);
            UpdateStatus($"Saved {Path.GetFileName(path)}. Copied sheet – {image.PixelWidth} × {image.PixelHeight}");
        }, "Copy sheet");
    }

    private async void SaveArchive()
    {
        if (Busy) return;
        var items = Picked();
        if (items.Length == 0) { UpdateStatus("Choose at least one screenshot"); return; }
        var dialog = new SaveFileDialog
        {
            Title = "Save screenshot archive", InitialDirectory = settings.Folder,
            FileName = "infershot-captures.zip", DefaultExt = ".zip", Filter = "ZIP archive|*.zip"
        };
        if (dialog.ShowDialog(this) != true) return;
        await RunAction(async () =>
        {
            await Task.Run(() => GalleryStorage.WriteArchive(dialog.FileName, items));
            trace($"gallery saved archive {dialog.FileName}");
            UpdateStatus($"Saved archive – {items.Length} screenshots");
        }, "Save archive");
    }

    private void DeleteSelection() => Delete(Picked().Select(item => item.File).ToArray());

    private void DeleteOne(GalleryItem item) => Delete([item.File]);

    private async void Delete(GalleryFile[] targets)
    {
        if (Busy || targets.Length == 0) return;
        await RunAction(async () =>
        {
            try
            {
                await Task.Run(() => GalleryStorage.MoveToRecovery(settings.Folder, targets));
            }
            finally
            {
                SetCopied(false);
                await ReloadItems();
            }
        }, $"Delete images. Recovery folder: {GalleryStorage.RecoveryFolder}", showError: true);
        if (scan.Items.Count == 0 && IsVisible) Close();
    }

    private async Task ReloadItems()
    {
        var size = TileSize(workArea, HeaderPixels);
        scan = await Task.Run(() => GalleryStorage.Read(settings, Math.Max(1, size - 4)));
        RefreshItems();
    }

    private async Task RunAction(Func<Task> run, string action, bool showError = false)
    {
        Busy = true;
        UpdateStatus();
        try { await run(); }
        catch (Exception error)
        {
            trace($"gallery {action} failed: {error.Message}");
            UpdateStatus($"{action}: {error.Message}");
            if (showError || error is GalleryImageChangedException)
                MessageBox.Show(this, error.Message, action, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Busy = false;
            // Keep any completion message while refreshing the enabled state.
            UpdateStatus(status);
        }
    }
}
