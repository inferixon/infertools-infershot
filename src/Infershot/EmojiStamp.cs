using System.Globalization;
using System.IO;

namespace Infershot;

internal static class EmojiStamp
{
    private static readonly Lazy<Dictionary<string, (int Offset, int Length)>> Glyphs = new(ReadIndex);

    internal static byte[]? ReadGlyph(string text)
    {
        if (!Glyphs.Value.TryGetValue(EmojiPresentationKey(text), out var glyph)) return null;

        // The unmodified Noto font already stores each color glyph as a PNG.
        using var font = typeof(EmojiStamp).Assembly.GetManifestResourceStream("Infershot.EmojiFont")!;
        font.Position = glyph.Offset;
        var png = new byte[glyph.Length];
        font.ReadExactly(png);
        return png;
    }

    private static Dictionary<string, (int Offset, int Length)> ReadIndex()
    {
        using var stream = typeof(EmojiStamp).Assembly.GetManifestResourceStream("Infershot.EmojiIndex")!;
        using var reader = new StreamReader(stream);
        var glyphs = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            var key = EmojiPresentationKey(fields[0]);
            var glyph = (int.Parse(fields[1], CultureInfo.InvariantCulture),
                int.Parse(fields[2], CultureInfo.InvariantCulture));
            if (!glyphs.TryAdd(key, glyph) && glyphs[key] != glyph)
                throw new InvalidDataException("Conflicting emoji artwork for a presentation variant.");
        }
        return glyphs;
    }

    // Clipboard sources may add VS16 even when Unicode lists the bare glyph
    // as fully qualified. Leave VS15 intact so explicit text stays text.
    private static string EmojiPresentationKey(string text) => text.Replace("\uFE0F", "", StringComparison.Ordinal);
}
