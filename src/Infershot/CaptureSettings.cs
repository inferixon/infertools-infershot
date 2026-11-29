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
    Shortcut Capture, Shortcut Fullscreen, Shortcut Manager, Shortcut Save, Shortcut Cancel, ToolbarOptions Toolbar)
{
    public static string UserStateFolder => Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ??
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Infershot");
    public static string DefaultPath => Path.Combine(UserStateFolder, "config.json");

    public static CaptureSettings Load(string path)
    {
        using var document = JsonDocument.Parse(File.Exists(path) ? File.ReadAllText(path) : "{}");
        return Parse(document.RootElement, path);
    }

    private static CaptureSettings Parse(JsonElement root, string path)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("Invalid configuration object.");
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
        var fullscreenDefault = new[] { "Ctrl+PrintScreen", "Alt+PrintScreen", "Ctrl+Shift+PrintScreen" }
            .First(value => Shortcut.Parse(value) != capture && Shortcut.Parse(value) != manager);
        var fullscreen = PrintShortcut(hotkeys, "fullscreen", fullscreenDefault);
        var gallery = Property(root, "gallery");
        return new CaptureSettings(folder, format, Math.Clamp(Integer(root, "quality", 95), 1, 100), mask,
            Property(root, "copy_to_clipboard").ValueKind != JsonValueKind.False,
            new FontFamily(String(text, "font_family", "Palatino Linotype")),
            Math.Clamp(Integer(text, "font_size", 24), 8, 96), LoadMarkup(root, hotkeys),
            new GalleryOptions(Math.Clamp(Integer(gallery, "limit", 20), 1, 50),
                Property(gallery, "show_screenshots").ValueKind == JsonValueKind.False &&
                Property(gallery, "show_sheets").ValueKind != JsonValueKind.False),
            capture, fullscreen, manager,
            Shortcut.Parse(String(hotkeys, "save", "Enter")),
            Shortcut.Parse(String(hotkeys, "cancel", "Escape")), LoadToolbar(root, path));
    }

    private static ToolbarOptions LoadToolbar(JsonElement root, string path)
    {
        var toolbar = Property(root, "toolbar");
        var tools = Property(toolbar, "tools");
        if (tools.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Array))
            throw new FormatException("Toolbar tools must be a list of tool names.");
        var entries = AnnotationToolbar.BuiltInTools.ToList();
        var custom = Property(toolbar, "custom_stamps");
        if (custom.ValueKind == JsonValueKind.Object)
            foreach (var entry in custom.EnumerateObject())
            {
                if (!ToolbarTool.IsStampId(entry.Name)) continue;
                if (entry.Value.ValueKind == JsonValueKind.String &&
                    entry.Value.GetString() is { } symbol && ToolbarTool.IsValidSymbol(symbol))
                    entries.Add(new ToolbarTool(Tool.CustomStamp, entry.Name, $"Stamp {symbol}", Symbol: symbol));
                else if (LoadStampImage(entry.Value, path) is { } image)
                    entries.Add(new ToolbarTool(Tool.CustomStamp, entry.Name,
                        String(entry.Value, "name", "Image stamp"), Image: image));
            }

        var order = ReadToolIds(Property(toolbar, "order")).Select((id, index) => (id, index))
            .DistinctBy(pair => pair.id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(pair => pair.id, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        var ordered = entries.DistinctBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(entry => order.GetValueOrDefault(entry.Id, int.MaxValue)).ToArray();
        var enabled = tools.ValueKind == JsonValueKind.Undefined ? ordered.Select(entry => entry.Id)
            : ReadToolIds(tools).Concat(ordered.Where(entry => entry.IsAction && !order.ContainsKey(entry.Id))
                .Select(entry => entry.Id));
        return new ToolbarOptions(ordered, enabled.ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    private static StampImage? LoadStampImage(JsonElement entry, string configPath)
    {
        if (Property(entry, "path") is { ValueKind: JsonValueKind.String } path &&
            StampImage.FromFile(configPath, path.GetString()!) is { } image)
            return image;
        return Property(entry, "png") is { ValueKind: JsonValueKind.String } legacy
            ? StampImage.FromLegacy(legacy.GetString()!) : null;
    }

    internal static JsonObject ImageStamp(string name, string path) => new()
    {
        ["name"] = name,
        ["path"] = path
    };

    internal static void MigrateStamps(string path)
    {
        if (!File.Exists(path)) return;
        Edit(path, root =>
        {
            if (root["toolbar"] is not JsonObject toolbar || toolbar["custom_stamps"] is not JsonObject stamps)
                return false;
            var migrated = false;
            foreach (var (id, value) in stamps.ToArray())
            {
                if (!ToolbarTool.IsStampId(id) || value is not JsonObject stamp ||
                    stamp["png"] is not JsonValue data || !data.TryGetValue<string>(out var png) ||
                    StampImage.FromLegacy(png) is not { } image)
                    continue;
                var name = stamp["name"] is JsonValue label && label.TryGetValue<string>(out var text) && text.Length > 0
                    ? text : "Image stamp";
                stamps[id] = ImageStamp(name, image.Store(path));
                migrated = true;
            }
            return migrated;
        });
    }

    private static IEnumerable<string> ReadToolIds(JsonElement list) =>
        list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)
            : [];

    private static Shortcut PrintShortcut(JsonElement hotkeys, string name, string fallback)
    {
        var shortcut = Shortcut.Parse(String(hotkeys, name, fallback));
        if (shortcut.Key != Key.PrintScreen)
            throw new FormatException($"The {name} shortcut must use PrintScreen.");
        return shortcut;
    }

    public static void SaveGalleryMode(string path, bool showSheets) => Update(path, root =>
    {
        var gallery = Section(root, "gallery");
        gallery["show_screenshots"] = !showSheets;
        gallery["show_sheets"] = showSheets;
    });

    internal static JsonObject Section(JsonObject root, string key)
    {
        if (root[key] is null) root[key] = new JsonObject();
        return root[key] as JsonObject ?? throw new FormatException($"Invalid {key} configuration.");
    }

    internal static CaptureSettings Update(string path, Action<JsonObject> edit, Action<CaptureSettings>? validate = null) =>
        Edit(path, root => { edit(root); return true; }, validate)!;

    private static CaptureSettings? Edit(string path, Func<JsonObject, bool> edit, Action<CaptureSettings>? validate = null)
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
        var previousStamps = StampPaths(root).Where(StampImage.IsStoredPath).ToArray();
        if (!edit(root)) return null;
        var json = root.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default)
        {
            WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        using var document = JsonDocument.Parse(json);
        var settings = Parse(document.RootElement, path);
        validate?.Invoke(settings);
        var temp = Path.Combine(folder, $"config-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, json + Environment.NewLine);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        // Keep the edit lock until cleanup finishes, so another edit cannot reuse a file mid-delete.
        foreach (var unused in previousStamps.Except(StampPaths(root), StringComparer.OrdinalIgnoreCase))
            StampImage.DeleteStoredFile(folder, unused);
        return settings;
    }

    private static IEnumerable<string> StampPaths(JsonObject root)
    {
        if (root["toolbar"] is not JsonObject toolbar || toolbar["custom_stamps"] is not JsonObject stamps)
            yield break;
        foreach (var entry in stamps)
            if (entry.Value is JsonObject stamp && stamp["path"] is JsonValue value &&
                value.TryGetValue<string>(out var path))
                yield return path.Replace('\\', '/');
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

internal sealed record GalleryOptions(int Limit, bool ShowSheets)
{
    public bool Includes(bool sheet) => sheet == ShowSheets;
}

internal sealed record ToolbarOptions(IReadOnlyList<ToolbarTool> Ordered, IReadOnlySet<string> Enabled);

internal sealed record ToolbarTool(Tool Kind, string Id, string Name, string? Symbol = null, StampImage? Image = null)
{
    public bool IsAction => Kind is Tool.Undo or Tool.Redo or Tool.Erase;

    public static bool IsStampId(string id) =>
        id.StartsWith("stamp_", StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(id.AsSpan(6), "N", out _);

    public static bool IsValidSymbol(string value) =>
        value.Length is > 0 and <= 32 && !value.Any(char.IsWhiteSpace) && !value.Any(char.IsControl) &&
        StringInfo.GetNextTextElementLength(value) == value.Length;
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

    public override string ToString() => Display(Key switch
    {
        Key.PrintScreen => "PrintScreen",
        Key.Return => "Enter",
        _ => Key.ToString()
    }, Modifiers);

    public string DisplayText => FormatForDisplay(ToString());

    internal static string FormatForDisplay(string value) =>
        value.Replace("LeftMouse", "LMB").Replace("RightMouse", "RMB").Replace("+", " + ");

    internal static string Display(string key, ModifierKeys modifiers)
    {
        var parts = new List<string>(5);
        if ((modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");
        parts.Add(key);
        return string.Join("+", parts);
    }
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

    public override string ToString() => Shortcut.Display(
        Button == MouseButton.Left ? "LeftMouse" : "RightMouse", Modifiers);

    public string DisplayText => Shortcut.FormatForDisplay(ToString());
}
