using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Media;

namespace Infershot;

internal sealed record CaptureSettings(
    string Folder, string Format, int Quality, string FilenameMask, bool Copy,
    FontFamily Font, double FontPoints, Brush Ink, Shortcut Capture, Shortcut Save, Shortcut Cancel)
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Infershot", "config.json");

    public static CaptureSettings Load(string path)
    {
        using var document = JsonDocument.Parse(File.Exists(path) ? File.ReadAllText(path) : "{}");
        var root = document.RootElement;
        var text = Property(root, "text");
        var hotkeys = Property(root, "hotkeys");
        var colors = Property(root, "colors");
        var ink = colors.ValueKind == JsonValueKind.Array && colors.GetArrayLength() > 0
            ? colors[0].GetString() : "#ff2020";
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(ink ?? "#ff2020"));
        brush.Freeze();

        var folder = String(root, "save_path", Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots"));
        folder = Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder));
        var format = String(root, "format", "png").ToLowerInvariant().TrimStart('.');
        if (format == "jpeg") format = "jpg";
        if (format is not ("png" or "jpg"))
            throw new FormatException("Capture format must be png or jpg.");

        var mask = String(root, "filename_mask", "ScreenShot-{nnn}");
        if (mask.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            mask.IndexOf("{nnn}", StringComparison.Ordinal) < 0 ||
            mask.IndexOf("{nnn}", StringComparison.Ordinal) != mask.LastIndexOf("{nnn}", StringComparison.Ordinal) ||
            mask.Length > 160)
            throw new FormatException("Filename mask must contain one {nnn} token and form a valid filename.");

        var capture = Shortcut.Parse(String(hotkeys, "rectangle", "PrintScreen"));
        if (capture.Key != Key.PrintScreen)
            throw new FormatException("The rectangle shortcut must use PrintScreen.");
        return new CaptureSettings(folder, format, Math.Clamp(Integer(root, "quality", 95), 1, 100), mask,
            Property(root, "copy_to_clipboard").ValueKind != JsonValueKind.False,
            new FontFamily(String(text, "font_family", "Palatino Linotype")),
            Math.Clamp(Integer(text, "font_size", 24), 8, 96), brush, capture,
            Shortcut.Parse(String(hotkeys, "save", "Enter")),
            Shortcut.Parse(String(hotkeys, "cancel", "Escape")));
    }

    private static JsonElement Property(JsonElement scope, string name) =>
        scope.ValueKind == JsonValueKind.Object && scope.TryGetProperty(name, out var value)
            ? value : default;

    private static string String(JsonElement scope, string name, string fallback)
    {
        var value = Property(scope, name);
        return value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()! : fallback;
    }

    private static int Integer(JsonElement scope, string name, int fallback)
    {
        var value = Property(scope, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number : fallback;
    }
}

internal readonly record struct Shortcut(Key Key, ModifierKeys Modifiers)
{
    public static Shortcut Parse(string value)
    {
        var parts = value.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = ModifierKeys.None;
        foreach (var part in parts.AsSpan(0, parts.Length - 1))
        {
            var modifier = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => ModifierKeys.Control,
                "shift" => ModifierKeys.Shift,
                "alt" => ModifierKeys.Alt,
                "win" or "windows" => ModifierKeys.Windows,
                _ => throw new FormatException($"Unknown modifier in {value}.")
            };
            modifiers |= modifier;
        }
        var name = parts[^1].ToLowerInvariant() switch
        {
            "prtscr" or "prtsc" or "snapshot" => "PrintScreen",
            "esc" => "Escape",
            _ => parts[^1]
        };
        var key = new KeyConverter().ConvertFromString(null, CultureInfo.InvariantCulture, name);
        if (key is not Key result || result == Key.None)
            throw new FormatException($"Unknown key in {value}.");
        return new Shortcut(result, modifiers);
    }

    public bool Matches(KeyEventArgs args) =>
        (args.Key == Key.System ? args.SystemKey : args.Key) == Key && Keyboard.Modifiers == Modifiers;
}
