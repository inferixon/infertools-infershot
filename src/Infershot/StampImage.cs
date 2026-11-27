using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Infershot;

internal sealed record StampImage(string Png, BitmapSource Bitmap)
{
    private const int MaxFileBytes = 4 * 1024 * 1024;
    private const int StoredSize = 256;
    private const int ImportSize = 2048;

    public static StampImage Import(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxFileBytes) throw new FormatException("Choose a PNG smaller than 4 MB.");
        var bitmap = ReadPng(file, ImportSize);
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
        return new StampImage(Convert.ToBase64String(bytes), ReadPng(buffer, StoredSize));
    }

    public static StampImage? FromConfig(string png)
    {
        // A canonical 256-by-256 PNG fits well within this bound.
        if (png.Length == 0 || png.Length > MaxFileBytes) return null;
        try
        {
            using var data = new MemoryStream(Convert.FromBase64String(png), writable: false);
            return new StampImage(png, ReadPng(data, StoredSize));
        }
        catch (Exception error) when (error is FormatException or IOException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static BitmapSource ReadPng(Stream stream, int limit)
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
