using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Infershot;

internal partial class SettingsWindow : Window
{
    private readonly string path;
    private readonly Action<CaptureSettings> applied;
    private readonly TextBox folder;
    private readonly RadioButton png;
    private readonly RadioButton jpeg;
    private readonly TextBox quality;
    private readonly ComboBox font;
    private readonly TextBox fontSize;
    private readonly TextBox colors;
    private readonly Dictionary<string, TextBox> shortcuts = new();
    private readonly Dictionary<Tool, CheckBox> tools = new();
    private readonly TextBlock preview;
    private readonly WrapPanel swatches;
    private readonly GalleryButton applyButton;
    private readonly GalleryButton closeButton;

    public bool Busy { get; private set; }

    public SettingsWindow(string path, CaptureSettings settings, Action<CaptureSettings> applied)
    {
        this.path = path;
        this.applied = applied;
        InitializeComponent();
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 30);
        if (SystemParameters.HighContrast)
        {
            Resources["Shell"] = SystemColors.WindowBrush;
            Resources["Surface"] = SystemColors.WindowBrush;
            Resources["Chrome"] = SystemColors.WindowTextBrush;
            Resources["Ink"] = SystemColors.WindowTextBrush;
            Resources["Muted"] = SystemColors.WindowTextBrush;
            Resources["Accent"] = SystemColors.HighlightBrush;
        }
        applyButton = new GalleryButton("apply", "Apply", Apply, 32);
        AutomationProperties.SetAutomationId(applyButton, "ApplyButton");
        ApplySlot.Child = applyButton;
        closeButton = new GalleryButton("close", "Close", Close, 28);
        CloseSlot.Child = closeButton;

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
        quality = TextField("Quality", "JPEG quality", settings.Quality.ToString(CultureInfo.InvariantCulture));
        quality.Width = 76;
        quality.HorizontalAlignment = HorizontalAlignment.Left;
        quality.IsEnabled = jpeg.IsChecked == true;
        jpeg.Checked += (_, _) => quality.IsEnabled = true;
        jpeg.Unchecked += (_, _) => quality.IsEnabled = false;
        AddRow(capture, "JPEG quality (1–100)", quality);

        var keys = Page("Hotkeys");
        keys.Children.Add(new TextBlock
        {
            Text = "Capture and manager use PrintScreen. Use LeftMouse or RightMouse for mouse bindings.",
            Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        });
        foreach (var (key, label, value) in Hotkeys(settings))
        {
            var field = TextField("Hotkey_" + key, label, value);
            shortcuts.Add(key, field);
            AddRow(keys, label, field);
        }

        var look = Page("Appearance");
        font = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, MinHeight = 32 };
        font.ItemsSource = Fonts.SystemFontFamilies.Select(family => family.Source).Append(settings.Font.Source)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);
        font.Text = settings.Font.Source;
        AutomationProperties.SetAutomationId(font, "AnnotationFont");
        AutomationProperties.SetName(font, "Annotation font");
        AddRow(look, "Annotation font", font);
        fontSize = TextField("FontSize", "Font size in points", ((int)settings.FontPoints).ToString(CultureInfo.InvariantCulture));
        fontSize.Width = 76;
        fontSize.HorizontalAlignment = HorizontalAlignment.Left;
        AddRow(look, "Font size (pt)", fontSize);
        colors = TextField("Colors", "Colors in hexadecimal", string.Join(", ", settings.Markup.Colors
            .Select(item => "#" + item.Color.ToString()[3..])));
        var palette = new DockPanel();
        var picker = new GalleryButton("add-color", "Add color", AddColor, 32) { Margin = new Thickness(5, 0, 0, 0) };
        DockPanel.SetDock(picker, Dock.Right);
        palette.Children.Add(picker);
        palette.Children.Add(colors);
        AddRow(look, "Palette (#RRGGBB)", palette);
        swatches = new WrapPanel { Margin = new Thickness(174, 2, 0, 4) };
        look.Children.Add(swatches);
        preview = new TextBlock { Text = "InferShot · Знімок", Margin = new Thickness(174, 12, 0, 4), TextWrapping = TextWrapping.Wrap };
        look.Children.Add(preview);
        font.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => RefreshPreview()));
        fontSize.TextChanged += (_, _) => RefreshPreview();
        colors.TextChanged += (_, _) => RefreshPreview();
        RefreshPreview();

        var icons = Page("Toolbar icons");
        var toolGrid = new UniformGrid { Columns = 2 };
        icons.Children.Add(toolGrid);
        foreach (var (tool, label) in AnnotationToolbar.BuiltInTools)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Image { Source = AnnotationToolbar.DrawTool(tool), Width = 28, Height = 28 });
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            var box = new CheckBox
            {
                Content = row, IsChecked = settings.ToolbarTools.Contains(tool),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            };
            AutomationProperties.SetAutomationId(box, "Tool_" + AnnotationToolbar.ToolKey(tool));
            AutomationProperties.SetName(box, label);
            tools.Add(tool, box);
            toolGrid.Children.Add(box);
        }
        Pages.SelectedIndex = 0;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !Busy && !font.IsDropDownOpen) Close();
        };
        Closing += (_, e) => e.Cancel = Busy;
    }

    private StackPanel Page(string title)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        Pages.Items.Add(new TabItem
        {
            Header = title,
            Content = new ScrollViewer
            {
                MaxHeight = Math.Max(120, MaxHeight - 118),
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

    private static void AddRow(Panel page, string label, FrameworkElement field)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(174) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock
        {
            Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(field, 1);
        row.Children.Add(field);
        page.Children.Add(row);
    }

    private void Browse()
    {
        var dialog = new OpenFolderDialog { Title = "Choose screenshot folder" };
        if (Directory.Exists(folder.Text)) dialog.InitialDirectory = folder.Text;
        if (dialog.ShowDialog(this) == true) folder.Text = dialog.FolderName;
    }

    private sealed record DialogOwner(nint Handle) : Forms.IWin32Window;

    private void AddColor()
    {
        using var dialog = new Forms.ColorDialog { FullOpen = true };
        if (dialog.ShowDialog(new DialogOwner(new WindowInteropHelper(this).Handle)) != Forms.DialogResult.OK) return;
        var color = dialog.Color;
        var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        colors.Text = string.IsNullOrWhiteSpace(colors.Text) ? hex : colors.Text.TrimEnd() + ", " + hex;
    }

    private string[] Palette() => colors.Text.Split([',', ';', '\r', '\n'],
        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private void RefreshPreview()
    {
        swatches.Children.Clear();
        Brush? first = null;
        foreach (var value in Palette())
        {
            if (value.Length != 7 || value[0] != '#' ||
                !uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _)) continue;
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            first ??= brush;
            swatches.Children.Add(new Border
            {
                Background = brush, Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1), BorderBrush = (Brush)FindResource("Chrome"),
                Margin = new Thickness(0, 0, 7, 4)
            });
        }
        preview.Foreground = first ?? Foreground;
        try { preview.FontFamily = string.IsNullOrWhiteSpace(font.Text) ? FontFamily : new FontFamily(font.Text); }
        catch (ArgumentException) { preview.FontFamily = FontFamily; }
        preview.FontSize = int.TryParse(fontSize.Text, out var size) ? Math.Clamp(size, 8, 96) * 4 / 3.0 : 24;
    }

    private static IEnumerable<(string Key, string Label, string Value)> Hotkeys(CaptureSettings s)
    {
        yield return ("rectangle", "Region capture", s.Capture.ToString());
        yield return ("screenshot_manager", "Screenshot manager", s.Manager.ToString());
        yield return ("save", "Save capture", s.Save.ToString());
        yield return ("cancel", "Cancel", s.Cancel.ToString());
        yield return ("undo", "Undo", s.Markup.Undo.ToString());
        yield return ("redo", "Redo", s.Markup.Redo.ToString());
        yield return ("redo_alternative", "Alternate redo", s.Markup.AlternateRedo.ToString());
        yield return ("line_start", "Start line", s.Markup.LineStart.ToString());
        yield return ("line_finish", "Finish line", s.Markup.LineFinish.ToString());
        yield return ("arrow_start", "Start arrow", s.Markup.ArrowStart.ToString());
        yield return ("arrow_finish", "Finish arrow", s.Markup.ArrowFinish.ToString());
    }

    private async void Apply()
    {
        if (Busy) return;
        Busy = true;
        Pages.IsEnabled = applyButton.IsEnabled = closeButton.IsEnabled = false;
        StatusText.Text = "";
        try
        {
            var output = Environment.ExpandEnvironmentVariables(folder.Text.Trim());
            if (!Path.IsPathFullyQualified(output)) throw new FormatException("Choose an absolute screenshot folder.");
            output = Path.GetFullPath(output);
            if (File.Exists(output)) throw new FormatException("The screenshot path points to a file.");
            var format = jpeg.IsChecked == true ? "jpg" : "png";
            var compression = Number(quality.Text, "JPEG quality", 1, 100);
            var fontName = font.Text.Trim();
            if (fontName.Length == 0) throw new FormatException("Choose an annotation font.");
            var points = Number(fontSize.Text, "Font size", 8, 96);
            var palette = Palette();
            var bindings = shortcuts.ToDictionary(entry => entry.Key, entry => entry.Value.Text.Trim());
            if (bindings.Values.Any(string.IsNullOrWhiteSpace)) throw new FormatException("Enter a value for every shortcut.");
            var enabled = tools.Where(entry => entry.Value.IsChecked == true)
                .Select(entry => AnnotationToolbar.ToolKey(entry.Key)).ToArray();
            var current = await Task.Run(() => CaptureSettings.Update(path, root =>
            {
                root["save_path"] = output;
                root["format"] = format;
                root["quality"] = compression;
                root["colors"] = new JsonArray(palette.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
                var text = CaptureSettings.Section(root, "text");
                text["font_family"] = fontName;
                text["font_size"] = points;
                var keys = CaptureSettings.Section(root, "hotkeys");
                foreach (var (key, binding) in bindings) keys[key] = binding;

                var toolbar = CaptureSettings.Section(root, "toolbar");
                var known = AnnotationToolbar.BuiltInTools.Select(entry => AnnotationToolbar.ToolKey(entry.Tool))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var entries = new JsonArray(enabled.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
                if (toolbar["tools"] is JsonArray previous)
                    foreach (var entry in previous)
                        if (entry is not JsonValue val || !val.TryGetValue<string>(out var key) || !known.Contains(key))
                            entries.Add(entry?.DeepClone());
                toolbar["tools"] = entries;
            }, ValidateBindings));
            applied(current);
            StatusText.Foreground = (Brush)FindResource("Ink");
            StatusText.Text = "Applied";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException
                                      or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
        {
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(255, 170, 173));
            StatusText.Text = error.Message;
        }
        finally
        {
            Busy = false;
            Pages.IsEnabled = applyButton.IsEnabled = closeButton.IsEnabled = true;
        }
    }

    private static int Number(string value, string label, int min, int max) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= min && parsed <= max
            ? parsed : throw new FormatException($"{label} must be between {min} and {max}.");

    private static void ValidateBindings(CaptureSettings settings)
    {
        if (settings.Capture == settings.Manager)
            throw new FormatException("Region capture and screenshot manager need different shortcuts.");
        var markup = settings.Markup;
        Shortcut[] keyboard = [settings.Save, settings.Cancel, markup.Undo, markup.Redo, markup.AlternateRedo];
        if (keyboard.Distinct().Count() != keyboard.Length || keyboard.Contains(new Shortcut(Key.Enter, ModifierKeys.Control)))
            throw new FormatException("Use distinct overlay shortcuts. Ctrl+Enter commits text.");
        if (markup.LineStart == markup.ArrowStart)
            throw new FormatException("Starting a line and starting an arrow need different shortcuts.");
    }

}
