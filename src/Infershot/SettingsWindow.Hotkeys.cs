using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Infershot;

internal partial class SettingsWindow
{
    private const double HotkeyLabelWidth = 166;

    private sealed class BindingRow(string key, string label, string value, TextBlock display)
    {
        public string Label { get; } = label;
        public bool IsMouse { get; } = key is "line_start" or "line_finish" or "arrow_start" or "arrow_finish";
        public bool NeedsPrintScreen { get; } = key is "rectangle" or "fullscreen" or "screenshot_manager";
        public bool AllowsEscape { get; } = key == "cancel";
        public TextBlock Display { get; } = display;
        public string Value { get; set; } = value;
    }

    private readonly Dictionary<string, BindingRow> shortcuts = new();
    private BindingRow? recording;
    public bool IsRecording => recording is not null && IsActive;

    private void BuildHotkeys(Panel page, CaptureSettings settings)
    {
        foreach (var (key, label, value) in Hotkeys(settings))
        {
            var display = new TextBlock
            {
                Text = Shortcut.FormatForDisplay(value), VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("Accent"), TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetAutomationId(display, "Hotkey_" + key);
            var binding = new BindingRow(key, label, value, display);
            shortcuts.Add(key, binding);
            var field = new DockPanel { Background = Brushes.Transparent };
            var gear = new GalleryButton("settings", $"Change {label.ToLowerInvariant()} shortcut", () =>
            {
                StopRecording();
                recording = binding;
                display.Text = binding.IsMouse ? "Click a mouse button…" : "Press a shortcut…";
            }, glyphSize: 16) { Margin = new Thickness(12, 0, 0, 0), Opacity = 0, IsHitTestVisible = false };
            AutomationProperties.SetAutomationId(gear, "ChangeHotkey_" + key);
            DockPanel.SetDock(gear, Dock.Right);
            field.Children.Add(gear);
            field.Children.Add(display);
            var row = AddRow(page, label, field, HotkeyLabelWidth);
            void Reveal()
            {
                gear.Opacity = row.IsMouseOver ? 1 : 0;
                gear.IsHitTestVisible = row.IsMouseOver;
            }
            row.MouseEnter += (_, _) => Reveal();
            row.MouseLeave += (_, _) => Reveal();
        }
    }

    private void StopRecording()
    {
        if (recording is null) return;
        recording.Display.Text = Shortcut.FormatForDisplay(recording.Value);
        recording = null;
    }

    private void StoreBinding(string value)
    {
        if (recording is not { } row) return;
        var existing = shortcuts.Values.FirstOrDefault(other => other != row && other.Value == value);
        var conflict = existing?.Label ?? (row.IsMouse ? null : ReservedHotkeyLabel(Shortcut.Parse(value)));
        if (conflict is not null)
        {
            StopRecording();
            ShowHotkeyConflict($"{Shortcut.FormatForDisplay(value)} is already used by {conflict}.");
            DraftChanged();
            return;
        }
        row.Value = value;
        StopRecording();
        if (showingHotkeyConflict) ClearStatus();
        DraftChanged();
    }

    public void RecordPrintScreen(ModifierKeys modifiers)
    {
        if (IsRecording && recording?.IsMouse == false)
            StoreBinding(new Shortcut(Key.PrintScreen, modifiers).ToString());
    }

    private void OnSettingsKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (recording is not { } binding)
        {
            if (key == Key.Escape && !Busy && !font.IsDropDownOpen)
            {
                e.Handled = true;
                Close();
            }
            return;
        }

        e.Handled = true;
        var modifiers = Keyboard.Modifiers;
        if (key == Key.Escape && modifiers == ModifierKeys.None && !binding.AllowsEscape)
        {
            StopRecording();
            return;
        }
        if (e.IsRepeat || key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed) return;
        if (binding.IsMouse)
            binding.Display.Text = "Click a mouse button…";
        else if (binding.NeedsPrintScreen && key != Key.PrintScreen)
            binding.Display.Text = "Press PrintScreen…";
        else
            StoreBinding(new Shortcut(key, modifiers).ToString());
    }

    private void OnSettingsMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (recording is not { } binding) return;
        if (binding.IsMouse && e.ChangedButton is MouseButton.Left or MouseButton.Right)
        {
            e.Handled = true;
            StoreBinding(new MouseShortcut(e.ChangedButton, Keyboard.Modifiers).ToString());
        }
        else if (!binding.IsMouse)
            StopRecording();
    }
}
