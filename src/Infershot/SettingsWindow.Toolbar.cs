using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Infershot;

internal partial class SettingsWindow
{
    private const string ToolDragFormat = "InferShot.ToolbarTool";
    private readonly List<ToolbarTool> toolOrder = [];
    private readonly HashSet<string> enabledTools = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> managedTools = new(StringComparer.OrdinalIgnoreCase);
    private readonly Canvas toolIcons = new();
    private Button addTool = null!;

    private bool CanAddToolbarIcon => toolOrder.Count + palette.Count + strokeChoices < ToolbarOptions.MaxIcons;

    private void RefreshToolbarAddButtons()
    {
        addTool.IsEnabled = CanAddToolbarIcon;
        if (addColor is not null) addColor.IsEnabled = CanAddToolbarIcon;
    }

    private void BuildToolbarEditor(Panel page, ToolbarOptions toolbar)
    {
        toolOrder.AddRange(toolbar.Ordered);
        managedTools.UnionWith(toolOrder.Select(entry => entry.Id));
        enabledTools.UnionWith(toolbar.Enabled.Where(managedTools.Contains));
        addTool = AnnotationToolbar.CreateButton("Add custom stamp", AnnotationToolbar.AddToolIcon(), AddStamp);
        addTool.Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetAutomationId(addTool, "AddCustomStamp");
        page.Children.Add(toolIcons);
        RenderToolbarEditor();
    }

    private void RenderToolbarEditor(string? focusId = null)
    {
        toolIcons.Children.Clear();
        for (var i = 0; i < toolOrder.Count; i++)
        {
            var entry = toolOrder[i];
            Button button = null!;
            button = AnnotationToolbar.CreateButton(entry.Name, AnnotationToolbar.DrawTool(entry), () =>
            {
                if (!enabledTools.Add(entry.Id)) enabledTools.Remove(entry.Id);
                SetToolAppearance(button, entry.Id);
                DraftChanged();
            });
            button.Margin = new Thickness(0, 0, 8, 8);
            AutomationProperties.SetAutomationId(button, "Tool_" + entry.Id);
            SetToolAppearance(button, entry.Id);
            EnableReorder(button, ToolDragFormat, i, MoveTool);
            button.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Delete && entry.Kind == Tool.CustomStamp)
                {
                    RemoveStamp(entry);
                    e.Handled = true;
                }
            };
            if (entry.Kind == Tool.CustomStamp)
                button.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; RemoveStamp(entry); };
            toolIcons.Children.Add(button);
            if (entry.Id == focusId) button.Focus();
        }
        toolIcons.Children.Add(addTool);
        RefreshToolbarAddButtons();
        FitSelectedPage();
        DraftChanged();
    }

    private static void EnableReorder(Button button, string format, int index, Action<int, int, bool> move)
    {
        button.AllowDrop = true;
        Point? press = null;
        button.PreviewMouseLeftButtonDown += (_, e) => press = e.GetPosition(button);
        button.PreviewMouseLeftButtonUp += (_, _) => press = null;
        button.PreviewMouseMove += (_, e) =>
        {
            if (press is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(button) - start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            press = null;
            button.ReleaseMouseCapture();
            DragDrop.DoDragDrop(button, new DataObject(format, index.ToString(CultureInfo.InvariantCulture)), DragDropEffects.Move);
        };
        button.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(format, false) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        button.Drop += (_, e) =>
        {
            if (e.Data.GetData(format, false) is string value && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var source))
                move(source, index, false);
            e.Handled = true;
        };
        button.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.Left or Key.Right)) return;
            move(index, index + (e.Key == Key.Left ? -1 : 1), true);
            e.Handled = true;
        };
    }

    private void SetToolAppearance(Button button, string id)
    {
        var enabled = enabledTools.Contains(id);
        ((Image)button.Content).Opacity = enabled ? 1 : .32;
        AutomationProperties.SetItemStatus(button, enabled ? "On" : "Off");
    }

    private void MoveTool(int source, int destination, bool restoreFocus)
    {
        if ((uint)source >= toolOrder.Count || (uint)destination >= toolOrder.Count || source == destination) return;
        var entry = toolOrder[source];
        toolOrder.RemoveAt(source);
        toolOrder.Insert(destination, entry);
        RenderToolbarEditor(restoreFocus ? entry.Id : null);
    }

    private void RemoveStamp(ToolbarTool entry)
    {
        toolOrder.Remove(entry);
        enabledTools.Remove(entry.Id);
        RenderToolbarEditor();
    }

    private void AddStamp()
    {
        if (!CanAddToolbarIcon) return;
        var dialog = new Window
        {
            Owner = this, Title = "InferShot • Custom Stamp", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Background = (Brush)FindResource("Shell"), Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize
        };
        var panel = new StackPanel { Width = 212, Margin = new Thickness(0, 14, 0, 14) };
        var symbol = TextField("StampSymbol", "Stamp symbol", "");
        symbol.TextAlignment = TextAlignment.Center;
        var symbolSlot = new Grid
        {
            Width = 54, VerticalAlignment = VerticalAlignment.Center
        };
        var emojiPreview = new Image
        {
            Width = 24, Height = 24, IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetName(emojiPreview, "Emoji preview");
        symbolSlot.Children.Add(symbol);
        symbolSlot.Children.Add(emojiPreview);
        foreach (var key in new[] { "Surface", "Ink", "Chrome", "Accent" })
            dialog.Resources[key] = FindResource(key);
        symbol.Style = (Style)FindResource(typeof(TextBox));
        ToolbarTool? imported = null;
        StampImage? pastedEmoji = null;
        var status = new TextBlock
        {
            Margin = new Thickness(14, 0, 14, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed
        };
        void AcceptImage(StampImage image, string name)
        {
            imported = new ToolbarTool(Tool.CustomStamp, $"stamp_{Guid.NewGuid():N}", name, Image: image);
            dialog.DialogResult = true;
        }
        void ShowImportError(Exception error)
        {
            status.Text = error.Message;
            status.Visibility = Visibility.Visible;
        }
        var import = new GalleryButton("screenshots", "Import image", () =>
        {
            var chooser = new OpenFileDialog { Title = "Import image", Filter = StampImage.ImportFilter };
            if (chooser.ShowDialog(dialog) != true) return;
            try
            {
                var image = StampImage.Import(chooser.FileName);
                var name = Path.GetFileNameWithoutExtension(chooser.FileName);
                AcceptImage(image, name.Length is > 0 and <= 80 ? $"Stamp {name}" : "Image stamp");
            }
            catch (Exception error) when (error is IOException or FormatException or ArgumentException
                                          or UnauthorizedAccessException or NotSupportedException)
            {
                ShowImportError(error);
            }
        }, size: 42);
        var confirm = new GalleryButton("apply", "Add stamp", () =>
        {
            if (pastedEmoji is { } emoji)
                AcceptImage(emoji, $"Emoji {symbol.Text}");
            else
                dialog.DialogResult = true;
        })
        {
            IsDefault = true, IsEnabled = false, VerticalAlignment = VerticalAlignment.Center
        };
        symbol.TextChanged += (_, _) =>
        {
            if (pastedEmoji is not null)
            {
                pastedEmoji = null;
                emojiPreview.Source = null;
                emojiPreview.Visibility = Visibility.Collapsed;
                symbol.ClearValue(ForegroundProperty);
            }
            var text = symbol.Text.Trim();
            var first = text[..StringInfo.GetNextTextElementLength(text)];
            if (!ToolbarTool.IsValidSymbol(first)) first = "";
            if (first != symbol.Text)
            {
                symbol.Text = first;
                symbol.CaretIndex = first.Length;
            }
            confirm.IsEnabled = first.Length > 0;
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        confirm.Margin = new Thickness(2, 0, 0, 0);
        actions.Children.Add(symbolSlot);
        actions.Children.Add(confirm);
        var row = new Grid();
        for (var column = 0; column < 5; column++)
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = column % 2 == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Grid.SetColumn(actions, 1);
        Grid.SetColumn(import, 3);
        row.Children.Add(actions);
        row.Children.Add(import);
        panel.Children.Add(row);
        panel.Children.Add(status);
        dialog.Content = panel;
        dialog.Loaded += (_, _) => symbol.Focus();
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) dialog.DialogResult = false;
            if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
            try
            {
                var data = Clipboard.GetDataObject();
                if (StampImage.PasteImage(data) is { } image)
                {
                    e.Handled = true;
                    AcceptImage(image, "Pasted image");
                    return;
                }
                var text = (data?.GetData(DataFormats.UnicodeText) as string)?.Trim();
                if (text is null || StampImage.FromEmoji(text) is not { } emoji) return;
                e.Handled = true;
                symbol.Text = text;
                symbol.CaretIndex = text.Length;
                pastedEmoji = emoji;
                symbol.Foreground = Brushes.Transparent;
                emojiPreview.Source = emoji.Bitmap;
                emojiPreview.Visibility = Visibility.Visible;
            }
            catch (Exception error) when (error is IOException or FormatException or ArgumentException or
                                          NotSupportedException or System.Runtime.InteropServices.ExternalException)
            {
                e.Handled = true;
                ShowImportError(error);
            }
        };
        if (dialog.ShowDialog() != true) return;
        var value = symbol.Text;
        var entry = imported ?? new ToolbarTool(Tool.CustomStamp, $"stamp_{Guid.NewGuid():N}", $"Stamp {value}", Symbol: value);
        var firstAction = toolOrder.FindIndex(tool => tool.IsAction);
        toolOrder.Insert(firstAction < 0 ? toolOrder.Count : firstAction, entry);
        managedTools.Add(entry.Id);
        enabledTools.Add(entry.Id);
        RenderToolbarEditor(entry.Id);
    }

    private void SaveToolbar(string configPath, JsonObject root, IReadOnlyList<ToolbarTool> layout, IReadOnlySet<string> enabled)
    {
        var toolbar = CaptureSettings.Section(root, "toolbar");
        UpdateIds("order", layout.Select(entry => entry.Id));
        UpdateIds("tools", layout.Where(entry => enabled.Contains(entry.Id)).Select(entry => entry.Id));
        var custom = layout.Where(entry => entry.Kind == Tool.CustomStamp).ToArray();
        if (custom.Length > 0 || toolbar["custom_stamps"] is JsonObject)
        {
            var stamps = CaptureSettings.Section(toolbar, "custom_stamps");
            var kept = custom.Select(entry => entry.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in stamps.Select(entry => entry.Key).Where(id => managedTools.Contains(id) && !kept.Contains(id)).ToArray())
                stamps.Remove(id);
            foreach (var entry in custom)
            {
                if (entry.Image is { } image)
                    stamps[entry.Id] = CaptureSettings.ImageStamp(entry.Name, image.Store(configPath));
                else stamps[entry.Id] = entry.Symbol;
            }
        }

        void UpdateIds(string key, IEnumerable<string> ids)
        {
            var entries = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
            if (toolbar[key] is JsonArray previous)
                foreach (var entry in previous)
                    if (entry is not JsonValue value || !value.TryGetValue<string>(out var id) || !managedTools.Contains(id))
                        entries.Add(entry?.DeepClone());
            toolbar[key] = entries;
        }
    }
}
