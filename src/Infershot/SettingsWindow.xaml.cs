using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Infershot;

internal partial class SettingsWindow : Window
{
    private const double LabelWidth = 124;
    private const double ColumnGap = 16;
    private const string ColorDragFormat = "InferShot.PaletteColor";
    private const string AppliedText = "Applied";
    private readonly string path;
    private readonly Action<CaptureSettings> applied;
    private readonly TextBox folder;
    private readonly RadioButton png;
    private readonly RadioButton jpeg;
    private readonly Slider quality;
    private readonly ToggleButton startup;
    private readonly ComboBox font;
    private readonly Slider fontSize;
    private readonly TextBlock preview;
    private readonly StackPanel hotkeysPage;
    private readonly List<Color> palette;
    private readonly int strokeChoices;
    private readonly StackPanel toolbarPage;
    private readonly Canvas swatches = new();
    private readonly GalleryButton addColor;
    private readonly GalleryButton applyButton;
    private readonly GalleryButton closeButton;
    private SettingsDraft? savedDraft;
    private bool showingHotkeyConflict;

    private sealed record SettingsDraft(
        (string Folder, string Format, int Quality, string Font, int Points) Fields,
        Color[] Colors, KeyValuePair<string, string>[] Bindings, ToolbarTool[] Tools, HashSet<string> Enabled,
        bool StartWithWindows)
    {
        public bool CaptureMatches(SettingsDraft other) => Fields == other.Fields &&
            Colors.SequenceEqual(other.Colors) && Bindings.SequenceEqual(other.Bindings) &&
            Tools.SequenceEqual(other.Tools) && Enabled.SetEquals(other.Enabled);
    }

    public bool Busy { get; private set; }

    public SettingsWindow(string path, CaptureSettings settings, Action<CaptureSettings> applied)
    {
        this.path = path;
        this.applied = applied;
        InitializeComponent();
        Title = WindowBrand.SettingsTitle;
        FontFamily = UiTypography.Font;
        if (SystemParameters.HighContrast)
        {
            Resources["Shell"] = SystemColors.WindowBrush;
            Resources["Surface"] = SystemColors.WindowBrush;
            Resources["Chrome"] = SystemColors.WindowTextBrush;
            Resources["Ink"] = SystemColors.WindowTextBrush;
            Resources["Muted"] = SystemColors.WindowTextBrush;
            Resources["Accent"] = SystemColors.HighlightBrush;
        }
        applyButton = new GalleryButton("apply", "Apply", Apply, 32) { IsEnabled = false };
        AutomationProperties.SetAutomationId(applyButton, "ApplyButton");
        ApplySlot.Child = applyButton;
        closeButton = WindowBrand.CreateCloseButton(this);
        CloseSlot.Child = closeButton;
        HeaderDragArea.Child = WindowBrand.Header(Title, (Brush)FindResource("Ink"));
        HeaderDragArea.MouseLeftButtonDown += (_, e) =>
        {
            if (Busy) return;
            e.Handled = true;
            DragMove();
            FitSelectedPage();
        };

        var capture = Page("Capture");
        folder = TextField("ScreenshotFolder", "Screenshot folder", settings.Folder);
        var location = new DockPanel();
        var browse = new GalleryButton("folder", "Browse for screenshot folder", Browse, 32) { Margin = new Thickness(5, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        location.Children.Add(browse);
        location.Children.Add(folder);
        AddRow(capture, "Screenshot folder", location);
        var formats = new StackPanel { Orientation = Orientation.Horizontal };
        png = new RadioButton { Content = "PNG", GroupName = "format", IsChecked = settings.Format == "png" };
        jpeg = new RadioButton { Content = "JPEG", GroupName = "format", IsChecked = settings.Format == "jpg",
            Margin = new Thickness(5, 0, 0, 0) };
        formats.Children.Add(png);
        formats.Children.Add(jpeg);
        AddRow(capture, "Format", formats);
        quality = new Slider { Minimum = 1, Maximum = 100, Value = settings.Quality };
        var qualityField = SliderField(quality, "Quality", "JPEG quality");
        qualityField.IsEnabled = jpeg.IsChecked == true;
        jpeg.Checked += (_, _) => qualityField.IsEnabled = true;
        jpeg.Unchecked += (_, _) => qualityField.IsEnabled = false;
        AddRow(capture, "JPEG quality", qualityField);

        startup = new ToggleButton
        {
            Style = (Style)FindResource("ToggleSwitch"),
            IsChecked = WindowsStartup.IsEnabled()
        };
        AutomationProperties.SetName(startup, "Start with Windows");
        AddRow(capture, "Start with Windows", startup);

        hotkeysPage = Page("Hotkeys");
        BuildHotkeys(hotkeysPage, settings);

        var look = Page("Appearance");
        font = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, MinHeight = 32 };
        font.ItemsSource = Fonts.SystemFontFamilies.Select(family => family.Source).Append(settings.Font.Source)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);
        font.Text = settings.Font.Source;
        AutomationProperties.SetAutomationId(font, "AnnotationFont");
        AutomationProperties.SetName(font, "Annotation font");
        AddRow(look, "Annotation font", font);
        fontSize = new Slider { Minimum = 8, Maximum = 96, Value = settings.FontPoints };
        AddRow(look, "Font size (pt)", SliderField(fontSize, "FontSize", "Font size in points"));
        preview = new TextBlock
        {
            Text = "InferShot · Screenshot", Margin = new Thickness(0, 12, 0, 4),
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
        };
        look.Children.Add(preview);
        font.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => RefreshPreview()));
        fontSize.ValueChanged += (_, _) => RefreshPreview();

        toolbarPage = Page("Toolbar icons");
        strokeChoices = settings.Markup.Widths.Length;
        palette = settings.Markup.Colors.Select(brush => brush.Color).ToList();
        BuildToolbarEditor(toolbarPage, settings.Toolbar);
        addColor = new GalleryButton("add-color", "Add color", AddColor, 32);
        toolbarPage.Children.Add(new Border { Margin = new Thickness(0, 14, 0, 0), Child = swatches });
        RefreshSwatches();
        Pages.SelectedIndex = 0;
        savedDraft = ReadDraft();
        folder.TextChanged += (_, _) => DraftChanged();
        png.Checked += (_, _) => DraftChanged();
        jpeg.Checked += (_, _) => DraftChanged();
        quality.ValueChanged += (_, _) => DraftChanged();
        startup.Checked += (_, _) => DraftChanged();
        startup.Unchecked += (_, _) => DraftChanged();
        font.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => DraftChanged()));
        font.SelectionChanged += (_, _) => DraftChanged();
        fontSize.ValueChanged += (_, _) => DraftChanged();

        PreviewKeyDown += OnSettingsKeyDown;
        PreviewMouseDown += OnSettingsMouseDown;
        Deactivated += (_, _) => StopRecording();
        Pages.SelectionChanged += (_, e) =>
        {
            if (e.Source != Pages) return;
            StopRecording();
            if (StatusText.Text == AppliedText) FinishApplied();
            FitSelectedPage();
        };
        Loaded += (_, _) => FitSelectedPage();
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, KeepInWorkArea);
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(FitSelectedPage);
        Closing += (_, e) => e.Cancel = Busy;
    }

    private void FitSelectedPage()
    {
        if (!IsLoaded) return;
        var handle = new WindowInteropHelper(this).Handle;
        var area = Forms.Screen.FromHandle(handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var scale = dpi.DpiScaleX;
        var unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
        var width = 30.0; // SettingsFrame border and outer grid margins.
        foreach (TabItem tab in Pages.Items)
        {
            tab.Measure(unconstrained);
            width += Math.Ceiling(tab.DesiredSize.Width * scale) / scale;
        }
        if (Pages.SelectedItem is TabItem { Content: ScrollViewer { Content: var page } })
        {
            if (page == toolbarPage)
            {
                const double chrome = 38;
                var available = area.Width / scale - chrome;
                ArrangeEditorRows(toolIcons, available, 42, 42);
                ArrangeEditorRows(swatches, available, 30, 36, 2);
                width = Math.Max(width, Math.Max(toolIcons.Width, swatches.Width) + chrome);
            }
            else if (page == hotkeysPage)
                width = Math.Max(width, 440);
        }

        MaxWidth = area.Width / scale;
        MaxHeight = area.Height / dpi.DpiScaleY;
        SettingsFrame.Width = Math.Min(width, MaxWidth);
        SizeToContent = SizeToContent.WidthAndHeight;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, KeepInWorkArea);
    }

    private void KeepInWorkArea()
    {
        if (!IsVisible) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (Native.GetWindowRect(handle, out var bounds))
        {
            var area = Forms.Screen.FromHandle(handle).WorkingArea;
            var left = Math.Clamp(bounds.Left, area.Left, Math.Max(area.Left, area.Right - (bounds.Right - bounds.Left)));
            var top = Math.Clamp(bounds.Top, area.Top, Math.Max(area.Top, area.Bottom - (bounds.Bottom - bounds.Top)));
            if (left != bounds.Left || top != bounds.Top)
                Native.SetWindowPos(handle, 0, left, top, 0, 0, 0x0015);
        }
    }

    private static void ArrangeEditorRows(Canvas panel, double available, double pitch, double rowHeight,
        double lastButtonExtra = 0)
    {
        var columns = Math.Min(20, ToolbarRows.FitColumns(available - lastButtonExtra, pitch));
        var rows = ToolbarRows.Fit(panel.Children.Count, columns);
        var index = 0;
        var width = 0.0;
        for (var row = 0; row < rows.RowCount; row++)
        {
            var count = rows.InRow(row);
            for (var column = 0; column < count; column++, index++)
            {
                var button = (FrameworkElement)panel.Children[index];
                var x = column * pitch;
                Canvas.SetLeft(button, x);
                Canvas.SetTop(button, row * rowHeight);
                width = Math.Max(width, x + button.Width + button.Margin.Left + button.Margin.Right);
            }
        }
        panel.Width = width;
        panel.Height = rows.RowCount * rowHeight;
        panel.HorizontalAlignment = HorizontalAlignment.Left;
    }

    private StackPanel Page(string title)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        Pages.Items.Add(new TabItem
        {
            Header = title,
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = stack
            }
        });
        return stack;
    }

    private static TextBox TextField(string id, string label, string value)
    {
        var box = new TextBox { Text = value };
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, label);
        return box;
    }

    private static Grid AddRow(Panel page, string label, FrameworkElement field, double labelWidth = LabelWidth)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColumnGap) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock
        {
            Text = label, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(field, 2);
        row.Children.Add(field);
        page.Children.Add(row);
        return row;
    }

    private void Browse()
    {
        var dialog = new OpenFolderDialog { Title = "Choose screenshot folder" };
        if (Directory.Exists(folder.Text)) dialog.InitialDirectory = folder.Text;
        if (dialog.ShowDialog(this) == true) folder.Text = dialog.FolderName;
    }

    private sealed record DialogOwner(nint Handle) : Forms.IWin32Window;

    private static DockPanel SliderField(Slider slider, string id, string label)
    {
        AutomationProperties.SetAutomationId(slider, id);
        AutomationProperties.SetName(slider, label);
        var row = new DockPanel();
        var value = new TextBlock { Width = 36, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        value.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Slider.Value))
        {
            Source = slider, StringFormat = "0"
        });
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(value);
        row.Children.Add(slider);
        return row;
    }

    private void AddColor()
    {
        if (!CanAddToolbarIcon) return;
        using var dialog = new Forms.ColorDialog { FullOpen = true };
        if (dialog.ShowDialog(new DialogOwner(new WindowInteropHelper(this).Handle)) != Forms.DialogResult.OK) return;
        palette.Add(Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B));
        RefreshSwatches();
    }

    private void RefreshSwatches(int focusIndex = -1)
    {
        swatches.Children.Clear();
        for (var i = 0; i < palette.Count; i++)
        {
            var index = i;
            var color = palette[i];
            var tile = new Button
            {
                Width = 22, Height = 22, Background = new SolidColorBrush(color), Cursor = Cursors.Hand,
                BorderThickness = new Thickness(1), BorderBrush = (Brush)FindResource("Chrome"),
                Template = GalleryButton.ButtonSkin(), Margin = new Thickness(0, 4, 8, 4)
            };
            AutomationProperties.SetName(tile, $"Palette color #{color.ToString()[3..]}");
            EnableReorder(tile, ColorDragFormat, index, MoveColor);
            void Remove()
            {
                palette.RemoveAt(index);
                RefreshSwatches();
            }
            tile.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; Remove(); };
            tile.PreviewKeyDown += (_, e) => { if (e.Key == Key.Delete) { e.Handled = true; Remove(); } };
            swatches.Children.Add(tile);
            if (index == focusIndex) tile.Focus();
        }
        swatches.Children.Add(addColor);
        RefreshToolbarAddButtons();
        FitSelectedPage();
        RefreshPreview();
        DraftChanged();
    }

    private void MoveColor(int source, int destination, bool restoreFocus)
    {
        if ((uint)source >= palette.Count || (uint)destination >= palette.Count || source == destination) return;
        var color = palette[source];
        palette.RemoveAt(source);
        palette.Insert(destination, color);
        RefreshSwatches(restoreFocus ? destination : -1);
    }

    private void RefreshPreview()
    {
        preview.Foreground = palette.Count > 0 ? new SolidColorBrush(palette[0]) : Foreground;
        try { preview.FontFamily = string.IsNullOrWhiteSpace(font.Text) ? FontFamily : new FontFamily(font.Text); }
        catch (ArgumentException) { preview.FontFamily = FontFamily; }
        preview.FontSize = fontSize.Value * 4 / 3.0;
    }

    private static IEnumerable<(string Key, string Label, Shortcut Binding)> KeyboardHotkeys(CaptureSettings s)
    {
        yield return ("rectangle", "Region capture", s.Capture);
        yield return ("fullscreen", "Monitor capture", s.Fullscreen);
        yield return ("screenshot_manager", "Screenshot manager", s.Manager);
        yield return ("save", "Save capture", s.Save);
        yield return ("cancel", "Cancel", s.Cancel);
        yield return ("undo", "Undo", s.Markup.Undo);
        yield return ("redo", "Redo", s.Markup.Redo);
    }

    private static IEnumerable<(string Key, string Label, string Value)> Hotkeys(CaptureSettings s)
    {
        foreach (var (key, label, binding) in KeyboardHotkeys(s))
            yield return (key, label, binding.ToString());
        yield return ("line_start", "Start line", s.Markup.LineStart.ToString());
        yield return ("line_finish", "Finish line", s.Markup.LineFinish.ToString());
        yield return ("arrow_start", "Start arrow", s.Markup.ArrowStart.ToString());
        yield return ("arrow_finish", "Finish arrow", s.Markup.ArrowFinish.ToString());
    }

    private SettingsDraft ReadDraft() => new(
        (folder.Text.Trim(), jpeg.IsChecked == true ? "jpg" : "png", (int)quality.Value, font.Text.Trim(), (int)fontSize.Value),
        palette.ToArray(), shortcuts.Select(entry => KeyValuePair.Create(entry.Key, entry.Value.Value)).ToArray(),
        toolOrder.ToArray(), enabledTools.ToHashSet(StringComparer.OrdinalIgnoreCase), startup.IsChecked == true);

    private void DraftChanged()
    {
        if (savedDraft is null || Busy) return;
        var draft = ReadDraft();
        var dirty = !savedDraft.CaptureMatches(draft) || savedDraft.StartWithWindows != draft.StartWithWindows;
        if (StatusText.Text == AppliedText)
        {
            if (!dirty) return;
            ClearStatus();
        }
        applyButton.IsEnabled = dirty;
        var target = dirty ? 1d : 0d;
        if (Equals(ApplySlot.GetAnimationBaseValue(OpacityProperty), target)) return;
        var from = ApplySlot.Opacity;
        ApplySlot.Opacity = target;
        ApplySlot.BeginAnimation(OpacityProperty, SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop }
            : null);
    }

    private async void Apply()
    {
        if (Busy || !applyButton.IsEnabled || savedDraft is not { } previous) return;
        var draft = ReadDraft();
        Busy = true;
        Pages.IsEnabled = applyButton.IsEnabled = closeButton.IsEnabled = false;
        ClearStatus();
        try
        {
            if (!previous.CaptureMatches(draft))
            {
                var current = await SaveCaptureSettings(draft);
                savedDraft = draft with { StartWithWindows = previous.StartWithWindows };
                applied(current);
            }
            if (previous.StartWithWindows != draft.StartWithWindows)
                WindowsStartup.SetEnabled(draft.StartWithWindows);
            savedDraft = draft;
            ShowApplied();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException
                                      or ArgumentException or NotSupportedException or System.Text.Json.JsonException
                                      or SecurityException or COMException)
        {
            if (error is HotkeyConflictException) ShowHotkeyConflict(error.Message);
            else ShowSettingsError(error.Message);
        }
        finally
        {
            Busy = false;
            Pages.IsEnabled = closeButton.IsEnabled = true;
            DraftChanged();
        }
    }

    private Task<CaptureSettings> SaveCaptureSettings(SettingsDraft draft) => Task.Run(() =>
    {
        var (pathText, format, compression, fontName, points) = draft.Fields;
        var output = Environment.ExpandEnvironmentVariables(pathText);
        if (!Path.IsPathFullyQualified(output)) throw new FormatException("Choose an absolute screenshot folder.");
        output = Path.GetFullPath(output);
        if (File.Exists(output)) throw new FormatException("The screenshot path points to a file.");
        if (fontName.Length == 0) throw new FormatException("Choose an annotation font.");
        var colors = draft.Colors.Select(value => "#" + value.ToString()[3..]).ToArray();
        return CaptureSettings.Update(path, root =>
        {
            root["save_path"] = output;
            root["format"] = format;
            root["quality"] = compression;
            root["colors"] = new JsonArray(colors.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
            var text = CaptureSettings.Section(root, "text");
            text["font_family"] = fontName;
            text["font_size"] = points;
            var keys = CaptureSettings.Section(root, "hotkeys");
            keys.Remove("redo_alternative");
            foreach (var (key, binding) in draft.Bindings) keys[key] = binding;

            SaveToolbar(path, root, draft.Tools, draft.Enabled);
        }, ValidateBindings);
    });

    private void ShowApplied()
    {
        StatusText.Foreground = (Brush)FindResource("Ink");
        StatusText.Text = AppliedText;
        FadeOut(SettingsFooter, TimeSpan.FromSeconds(2), FinishApplied);
    }

    private void ShowSettingsError(string message)
    {
        StatusText.Foreground = new SolidColorBrush(Color.FromRgb(255, 170, 173));
        StatusText.Text = message;
    }

    private void ShowHotkeyConflict(string message)
    {
        ClearStatus();
        showingHotkeyConflict = true;
        ShowSettingsError(message);
        FadeOut(StatusText, TimeSpan.FromSeconds(3), ClearStatus);
    }

    private static void FadeOut(FrameworkElement element, TimeSpan delay, Action finished)
    {
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 220 : 0))
        {
            BeginTime = delay
        };
        fade.Completed += (_, _) => finished();
        element.BeginAnimation(OpacityProperty, fade);
    }

    private void FinishApplied()
    {
        ApplySlot.BeginAnimation(OpacityProperty, null);
        ApplySlot.Opacity = 0;
        ClearStatus();
    }

    private void ClearStatus()
    {
        showingHotkeyConflict = false;
        StatusText.Text = "";
        StatusText.BeginAnimation(OpacityProperty, null);
        SettingsFooter.BeginAnimation(OpacityProperty, null);
    }

    private static void ValidateBindings(CaptureSettings settings)
    {
        var assigned = new Dictionary<Shortcut, string>();
        foreach (var (_, label, binding) in KeyboardHotkeys(settings))
        {
            var other = ReservedHotkeyLabel(binding) ?? assigned.GetValueOrDefault(binding);
            if (other is not null)
                throw new HotkeyConflictException($"{binding.DisplayText} is assigned to both {other} and {label}.");
            assigned.Add(binding, label);
        }
        if (settings.Markup.LineStart == settings.Markup.ArrowStart)
            throw new HotkeyConflictException("Starting a line and starting an arrow need different shortcuts.");
    }

    private sealed class HotkeyConflictException(string message) : FormatException(message);

    private static string? ReservedHotkeyLabel(Shortcut binding) => (binding.Key, binding.Modifiers) switch
    {
        (Key.Enter, ModifierKeys.Control) => "Commit text",
        (Key.F1, ModifierKeys.None) => "Help",
        _ => null
    };
}
