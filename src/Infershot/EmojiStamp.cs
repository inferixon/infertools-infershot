using System.Globalization;
using System.IO;

namespace Infershot;

internal static class EmojiStamp
{
    private static readonly Lazy<Dictionary<string, (int Offset, int Length)>> Glyphs = new(ReadIndex);

    internal static byte[]? ReadGlyph(string text)
    {
        if (!Glyphs.Value.TryGetValue(text, out var glyph)) return null;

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
            glyphs.Add(fields[0], (int.Parse(fields[1], CultureInfo.InvariantCulture),
                int.Parse(fields[2], CultureInfo.InvariantCulture)));
        }
        return glyphs;
    }
}
