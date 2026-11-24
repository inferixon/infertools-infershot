using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using System.Windows.Media;

namespace Infershot;

internal sealed record CaptureSettings(
    string Folder, string Format, int Quality, string FilenameMask, bool Copy,
    FontFamily Font, double FontPoints, MarkupOptions Markup, GalleryOptions Gallery,
    Shortcut Capture, Shortcut Manager, Shortcut Save, Shortcut Cancel)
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

        var capture = PrintShortcut(hotkeys, "rectangle", "PrintScreen");
        var manager = PrintShortcut(hotkeys, "screenshot_manager", "Shift+PrintScreen");
        var gallery = Property(root, "gallery");
        return new CaptureSettings(folder, format, Math.Clamp(Integer(root, "quality", 95), 1, 100), mask,
            Property(root, "copy_to_clipboard").ValueKind != JsonValueKind.False,
            new FontFamily(String(text, "font_family", "Palatino Linotype")),
            Math.Clamp(Integer(text, "font_size", 24), 8, 96), LoadMarkup(root, hotkeys),
            new GalleryOptions(Math.Clamp(Integer(gallery, "limit", 20), 1, 50),
                Property(gallery, "show_screenshots").ValueKind != JsonValueKind.False,
                Property(gallery, "show_sheets").ValueKind != JsonValueKind.False),
            capture, manager,
            Shortcut.Parse(String(hotkeys, "save", "Enter")),
            Shortcut.Parse(String(hotkeys, "cancel", "Escape")));
    }

    private static Shortcut PrintShortcut(JsonElement hotkeys, string name, string fallback)
    {
        var shortcut = Shortcut.Parse(String(hotkeys, name, fallback));
        if (shortcut.Key != Key.PrintScreen)
            throw new FormatException($"The {name} shortcut must use PrintScreen.");
        return shortcut;
    }

    public static void SaveGalleryFilter(string path, bool sheets, bool enabled)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        using var fileLock = new FileStream(Path.ChangeExtension(path, ".json.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        // Match the Python runtime's byte-range lock while merging a single key.
        for (var attempt = 0; ; attempt++)
        {
            try { fileLock.Lock(fileLock.Length, 1); break; }
            catch (IOException) when (attempt < 9) { Thread.Sleep(100); }
        }
        var root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : new JsonObject();
        if (root is null) throw new FormatException("Invalid configuration object.");
        if (root["gallery"] is null) root["gallery"] = new JsonObject();
        if (root["gallery"] is not JsonObject gallery) throw new FormatException("Invalid gallery configuration.");
        gallery[sheets ? "show_sheets" : "show_screenshots"] = enabled;
        var temp = Path.Combine(folder, $"config-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default)
            {
                WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }) + Environment.NewLine);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static MarkupOptions LoadMarkup(JsonElement root, JsonElement hotkeys)
    {
        var palette = Property(root, "colors");
        string[] colors = palette.ValueKind switch
        {
            JsonValueKind.Undefined => ["#ff2020", "#22c55e"],
            JsonValueKind.Array => [.. palette.EnumerateArray().Select(value =>
                value.ValueKind == JsonValueKind.String ? value.GetString()! : "")],
            _ => throw new FormatException("Colors must be a list of #RRGGBB values.")
        };
        var brushes = colors.Select(color =>
        {
            if (color.Length != 7 || color[0] != '#' ||
                !uint.TryParse(color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _))
                throw new FormatException("Colors must be a list of #RRGGBB values.");
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }).ToArray();
        var stroke = Property(root, "stroke");
        var width = Math.Clamp(Integer(stroke, "width", 5), 1, 24);
        var choices = Property(stroke, "choices");
        int[] widths = choices.ValueKind switch
        {
            JsonValueKind.Undefined => [3, 5, 9],
            JsonValueKind.Array when choices.GetArrayLength() > 0 => [.. choices.EnumerateArray()
                .Select(value => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var choice)
                    && choice is >= 1 and <= 24 ? choice
                    : throw new FormatException("Stroke choices must be integer widths from 1 to 24."))
                .Distinct()],
            _ => throw new FormatException("Stroke choices must be a non-empty list.")
        };
        if (!widths.Contains(width)) widths = [.. widths, width];

        int Size(string stamp) => Math.Clamp(Integer(Property(root, stamp), "size", 48), 16, 256);
        return new MarkupOptions(brushes, width, widths, Math.Clamp(Integer(root, "undo_limit", 20), 1, 100),
            Size("cross"), Size("question"), Size("repair"),
            Shortcut.Parse(String(hotkeys, "undo", "Ctrl+Z")),
            Shortcut.Parse(String(hotkeys, "redo", "Ctrl+Shift+Z")),
            Shortcut.Parse(String(hotkeys, "redo_alternative", "Ctrl+Y")),
            MouseShortcut.Parse(String(hotkeys, "line_start", "Ctrl+LeftMouse")),
            MouseShortcut.Parse(String(hotkeys, "line_finish", "LeftMouse")),
            MouseShortcut.Parse(String(hotkeys, "arrow_start", "Ctrl+RightMouse")),
            MouseShortcut.Parse(String(hotkeys, "arrow_finish", "RightMouse")));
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

internal sealed record GalleryOptions(int Limit, bool ShowScreenshots, bool ShowSheets)
{
    public bool Includes(bool sheet) => sheet ? ShowSheets : ShowScreenshots;
}

internal sealed record MarkupOptions(
    SolidColorBrush[] Colors, int Width, int[] Widths, int HistoryLimit,
    int CrossSize, int QuestionSize, int RepairSize, Shortcut Undo, Shortcut Redo, Shortcut AlternateRedo,
    MouseShortcut LineStart, MouseShortcut LineFinish, MouseShortcut ArrowStart, MouseShortcut ArrowFinish);

internal readonly record struct Shortcut(Key Key, ModifierKeys Modifiers)
{
    public static Shortcut Parse(string value)
    {
        var (name, modifiers) = Split(value);
        name = name.ToLowerInvariant() switch
        {
            "prtscr" or "prtsc" or "snapshot" => "PrintScreen",
            "esc" => "Escape",
            _ => name
        };
        var key = new KeyConverter().ConvertFromString(null, CultureInfo.InvariantCulture, name);
        if (key is not Key result || result == Key.None)
            throw new FormatException($"Unknown key in {value}.");
        return new Shortcut(result, modifiers);
    }

    internal static (string Name, ModifierKeys Modifiers) Split(string value)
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
        return (parts[^1], modifiers);
    }

    public bool Matches(KeyEventArgs args) =>
        (args.Key == Key.System ? args.SystemKey : args.Key) == Key && Keyboard.Modifiers == Modifiers;
}

internal readonly record struct MouseShortcut(MouseButton Button, ModifierKeys Modifiers)
{
    public static MouseShortcut Parse(string value)
    {
        var (name, modifiers) = Shortcut.Split(value);
        var button = name.ToLowerInvariant() switch
        {
            "leftmouse" or "lmb" or "mouse1" => MouseButton.Left,
            "rightmouse" or "rmb" or "mouse3" => MouseButton.Right,
            _ => throw new FormatException($"Unknown mouse button in {value}.")
        };
        return new MouseShortcut(button, modifiers);
    }

    public bool Matches(MouseButton button) => Button == button && Keyboard.Modifiers == Modifiers;
}
