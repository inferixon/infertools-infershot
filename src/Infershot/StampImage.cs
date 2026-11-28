using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Infershot;

internal sealed record StampImage(BitmapSource Bitmap, string? RelativePath = null, byte[]? PendingPng = null)
{
    private const int MaxFileBytes = 4 * 1024 * 1024;
    private const int StoredSize = 256;
    private const int ImportSize = 2048;
    private const string PathPrefix = "stamps/";
    internal const string ImportFilter =
        "Stamp images|*.png;*.apng;*.svg;*.tif;*.tiff;*.webp;*.ico;*.gif;*.bmp;*.jxr;*.wdp;*.hdp|All files|*.*";

    public static StampImage Import(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxFileBytes) throw new FormatException("Choose an image no larger than 4 MiB.");
        var bitmap = Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase)
            ? StampSvg.Render(file, StoredSize) : ReadRaster(file);
        return Encode(bitmap);
    }

    internal static StampImage? PasteImage(IDataObject? data)
    {
        // Browsers can provide PNG alongside a Windows bitmap. Prefer PNG to retain alpha.
        if (data?.GetData("PNG", autoConvert: false) is Stream png)
        {
            using (png)
            {
                if (png.Length > MaxFileBytes) throw new FormatException("Choose an image no larger than 4 MiB.");
                png.Position = 0;
                return Encode(ReadRaster(png));
            }
        }
        if (data?.GetData(DataFormats.Bitmap) is not BitmapSource bitmap) return null;
        CheckImportDimensions(bitmap);
        return Encode(CopyPixels(bitmap));
    }

    internal static StampImage? FromEmoji(string text)
    {
        if ((text.Length == 1 && char.IsAscii(text[0])) || !ToolbarTool.IsValidSymbol(text) ||
            !Emoji.Wpf.EmojiData.LookupByText.ContainsKey(text)) return null;

        var glyph = new DrawingImage();
        Emoji.Wpf.Image.SetSource(glyph, text);
        if (!(glyph.Width > 0 && glyph.Height > 0)) return null;

        var scale = StoredSize / Math.Max(glyph.Width, glyph.Height);
        var width = Math.Clamp((int)Math.Round(glyph.Width * scale), 1, StoredSize);
        var height = Math.Clamp((int)Math.Round(glyph.Height * scale), 1, StoredSize);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
            drawing.DrawImage(glyph, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return Encode(bitmap);
    }

    private static StampImage Encode(BitmapSource bitmap)
    {
        var size = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        BitmapSource image = bitmap;
        if (size > StoredSize)
        {
            var scale = (double)StoredSize / size;
            // WPF requires both output dimensions to remain at least one pixel.
            image = new TransformedBitmap(bitmap, new ScaleTransform(
                Math.Max(scale, 1.0 / bitmap.PixelWidth), Math.Max(scale, 1.0 / bitmap.PixelHeight)));
        }
        using var buffer = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(buffer);
        var bytes = buffer.ToArray();
        buffer.Position = 0;
        return new StampImage(ReadPng(buffer, StoredSize), PendingPng: bytes);
    }

    private static BitmapSource ReadRaster(Stream stream)
    {
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        var frame = decoder is IconBitmapDecoder
            ? decoder.Frames.MaxBy(icon => (long)icon.PixelWidth * icon.PixelHeight)
            : decoder.Frames.FirstOrDefault();
        if (frame is null) throw new FormatException("The image has no frames.");
        CheckImportDimensions(frame);
        return CopyPixels(frame);
    }

    private static void CheckImportDimensions(BitmapSource bitmap)
    {
        if (bitmap.PixelWidth is < 1 or > ImportSize || bitmap.PixelHeight is < 1 or > ImportSize)
            throw new FormatException($"Image dimensions must be within {ImportSize} × {ImportSize} pixels.");
    }

    public static StampImage? FromLegacy(string png)
    {
        // A canonical 256-by-256 PNG fits well within this bound.
        if (png.Length == 0 || png.Length > MaxFileBytes) return null;
        try
        {
            var bytes = Convert.FromBase64String(png);
            using var data = new MemoryStream(bytes, writable: false);
            return new StampImage(ReadPng(data, StoredSize), PendingPng: bytes);
        }
        catch (Exception error) when (error is FormatException or IOException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    internal static bool IsStoredPath(string relativePath) =>
        relativePath.StartsWith(PathPrefix, StringComparison.Ordinal) &&
        relativePath.Length == PathPrefix.Length + 68 &&
        relativePath.EndsWith(".png", StringComparison.Ordinal) &&
        relativePath.AsSpan(PathPrefix.Length, 64).IndexOfAnyExcept("0123456789abcdef") < 0;

    public static StampImage? FromFile(string configPath, string relativePath)
    {
        if (!IsStoredPath(relativePath)) return null;
        try
        {
            using var file = new FileStream(Path.Combine(Path.GetDirectoryName(configPath)!, relativePath),
                FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return file.Length <= MaxFileBytes ? new StampImage(ReadPng(file, StoredSize), relativePath) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or
                                      ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public string Store(string configPath)
    {
        if (RelativePath is not null) return RelativePath;
        var png = PendingPng ?? throw new InvalidOperationException("Stamp image data is missing.");
        var hash = SHA256.HashData(png);
        var relativePath = $"{PathPrefix}{Convert.ToHexStringLower(hash)}.png";
        var destination = Path.Combine(Path.GetDirectoryName(configPath)!, relativePath);
        var folder = Path.GetDirectoryName(destination)!;
        if (File.Exists(destination))
        {
            using var existing = File.OpenRead(destination);
            if (existing.Length == png.Length && SHA256.HashData(existing).AsSpan().SequenceEqual(hash))
                return relativePath;
        }
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, png);
            File.Move(temp, destination, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return relativePath;
    }

    internal static void DeleteStoredFile(string configFolder, string relativePath)
    {
        if (!IsStoredPath(relativePath)) return;
        var target = Path.Combine(configFolder, relativePath);
        try
        {
            var folder = new DirectoryInfo(Path.GetDirectoryName(target)!);
            if (folder.Exists && (folder.Attributes & FileAttributes.ReparsePoint) == 0)
                File.Delete(target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The configuration has already been committed.
            System.Diagnostics.Trace.TraceWarning("Could not remove an unused stamp: {0}", error.Message);
        }
    }

    internal static BitmapSource ReadPng(Stream stream, int limit)
    {
        Span<byte> header = stackalloc byte[24];
        stream.ReadExactly(header);
        if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !header[8..16].SequenceEqual("\0\0\0\rIHDR"u8))
            throw new FormatException("Choose a PNG image.");
        var width = BinaryPrimitives.ReadUInt32BigEndian(header[16..20]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(header[20..24]);
        if (width < 1 || height < 1 || width > limit || height > limit)
            throw new FormatException($"PNG dimensions must be within {limit} × {limit} pixels.");
        stream.Position = 0;
        var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        return CopyPixels(frame);
    }

    private static BitmapSource CopyPixels(BitmapSource frame)
    {
        // A BitmapFrame retains its dispatcher-bound decoder even when frozen.
        BitmapSource bgra = frame.Format == PixelFormats.Bgra32 ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        var bitmap = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    public void Draw(DrawingContext drawing, Point center, double size)
    {
        var scale = size / Math.Max(Bitmap.PixelWidth, Bitmap.PixelHeight);
        var width = Bitmap.PixelWidth * scale;
        var height = Bitmap.PixelHeight * scale;
        drawing.DrawImage(Bitmap, new Rect(center.X - width / 2, center.Y - height / 2, width, height));
    }
}
