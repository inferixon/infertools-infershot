using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Infershot;

internal sealed record GalleryFile(string Path, DateTime Modified, long Length, bool IsSheet)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

internal sealed record GalleryScan(IReadOnlyList<GalleryItem> Items);

internal sealed class GalleryImageChangedException(string name)
    : IOException($"“{name}” changed or is unavailable. Reopen Screenshot Manager and try again.");

internal sealed class GalleryItem(GalleryFile file, int width, int height, BitmapSource thumbnail)
{
    public GalleryFile File { get; } = file;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public BitmapSource Thumbnail { get; } = thumbnail;

    public BitmapSource FullImage() => GalleryStorage.ReadFullImage(this);
}

internal static class GalleryStorage
{
    private const long MaximumPixels = 100_000_000;
    private const long MaximumFileBytes = 128 * 1024 * 1024;
    private const int ThumbnailBudgetBytes = 48 * 1024 * 1024;
    private const int ThumbnailBytesPerPixel = 4;
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };

    private static BitmapSource Decode(Stream stream, int decodeWidth = 0, int decodeHeight = 0)
    {
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.DecodePixelWidth = decodeWidth;
        image.DecodePixelHeight = decodeHeight;
        image.EndInit();
        image.Freeze();
        return image;
    }
    private static FileStream OpenImage(GalleryFile file)
    {
        if (!CanMove(file.Path)) throw new GalleryImageChangedException(file.Name);
        var stream = File.Open(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length != file.Length || File.GetLastWriteTimeUtc(stream.SafeFileHandle) != file.Modified)
                throw new GalleryImageChangedException(file.Name);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal static BitmapSource ReadFullImage(GalleryItem item)
    {
        using var stream = OpenImage(item.File);
        // Verify the dimensions before decoding in case a replacement preserved file metadata.
        if (Dimensions(stream) != (item.Width, item.Height))
            throw new GalleryImageChangedException(item.File.Name);
        return Decode(stream);
    }

    private static (int Width, int Height) Dimensions(Stream stream)
    {
        var frame = BitmapDecoder.Create(stream,
            BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.None).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    private static BitmapSource Thumbnail(Stream stream, int width, int height, int size)
    {
        var image = width >= height
            ? Decode(stream, Math.Min(size, width))
            : Decode(stream, decodeHeight: Math.Min(size, height));
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = pixels.PixelWidth * ThumbnailBytesPerPixel;
        var buffer = new byte[stride * pixels.PixelHeight];
        pixels.CopyPixels(buffer, stride, 0);
        // Keep only the preview pixels, releasing the decoder and its source.
        var preview = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, pixels.DpiX, pixels.DpiY,
            PixelFormats.Bgra32, null, buffer, stride);
        preview.Freeze();
        return preview;
    }

    public static string RecoveryFolder => Path.Combine(CaptureSettings.UserStateFolder, "Trash");

    private static IEnumerable<GalleryFile> Enumerate(string folder)
    {
        // Enumerate direct files only. Missing folders are normal on first run.
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) continue;
            var sheet = file.Name.StartsWith("ScreenSheet-", StringComparison.OrdinalIgnoreCase);
            if (ImageExtensions.Contains(file.Extension) && file.Length is > 0 and <= MaximumFileBytes)
                yield return new GalleryFile(file.FullName, file.LastWriteTimeUtc, file.Length, sheet);
        }
    }

    public static GalleryScan Read(CaptureSettings settings, int thumbnailSize)
    {
        var files = Enumerate(settings.Folder).OrderByDescending(file => file.Modified)
            .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var items = new List<GalleryItem>();
        var shotCount = 0;
        var sheetCount = 0;
        var limit = settings.Gallery.Limit;
        // Reserve room for the configured number of both screenshots and sheets, even if every preview is square.
        thumbnailSize = Math.Min(thumbnailSize,
            (int)Math.Sqrt(ThumbnailBudgetBytes / (2L * limit * ThumbnailBytesPerPixel)));
        foreach (var file in files)
        {
            if ((file.IsSheet ? sheetCount : shotCount) >= limit) continue;
            try
            {
                using var stream = OpenImage(file);
                var (width, height) = Dimensions(stream);
                if (width <= 0 || height <= 0 || (long)width * height > MaximumPixels) continue;
                items.Add(new GalleryItem(file, width, height, Thumbnail(stream, width, height, thumbnailSize)));
                if (file.IsSheet) sheetCount++;
                else shotCount++;
                if (shotCount == limit && sheetCount == limit) break;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                NotSupportedException or ArgumentException or InvalidOperationException or FileFormatException)
            {
                // A file can be corrupt, partially written, unsupported or gone.
            }
        }
        return new GalleryScan(items);
    }

    public static string Rename(GalleryFile file, string basename)
    {
        basename = basename.Trim();
        if (basename.Length == 0 || basename.EndsWith('.') ||
            basename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new IOException("Choose a valid file name.");
        const string sheetPrefix = "ScreenSheet-";
        if (file.IsSheet && !basename.StartsWith(sheetPrefix, StringComparison.OrdinalIgnoreCase))
            basename = sheetPrefix + basename;
        if (!file.IsSheet && basename.StartsWith(sheetPrefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The ScreenSheet- prefix is reserved for sheets.");

        var destination = Path.Combine(Path.GetDirectoryName(file.Path)!, basename + Path.GetExtension(file.Path));
        if (string.Equals(destination, file.Path, StringComparison.Ordinal)) return file.Path;
        if (!CanMove(file.Path)) throw new IOException("The original capture is no longer available.");
        File.Move(file.Path, destination);
        return destination;
    }

    public static void MoveToRecovery(string folder, IReadOnlyList<GalleryFile> files)
    {
        if (files.Count == 0) return;
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(folder, Path.GetDirectoryName(Path.GetFullPath(file.Path))) ||
                !paths.Add(file.Path) || !CanMove(file.Path))
                throw new IOException("The screenshot folder changed. Reopen the manager and try again.");
        }

        var batch = Path.Combine(RecoveryFolder, $"screenshots-{Guid.NewGuid():N}");
        Directory.CreateDirectory(batch);
        File.WriteAllText(Path.Combine(batch, "restore.json"), JsonSerializer.Serialize(
            new { source = folder, files = files.Select(file => file.Name).ToArray() }));
        foreach (var file in files)
        {
            if (!CanMove(file.Path)) throw new IOException("A screenshot changed while moving it to recovery.");
            File.Move(file.Path, Path.Combine(batch, file.Name));
        }
    }

    private static bool CanMove(string path) => File.Exists(path) &&
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    public static void WriteArchive(string destination, IReadOnlyList<GalleryItem> selected)
    {
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".infershot-{Guid.NewGuid():N}.tmp");
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var item in selected)
                {
                    var stem = Path.GetFileNameWithoutExtension(item.File.Name);
                    var name = stem + ".png";
                    for (var i = 2; !used.Add(name); i++) name = $"{stem}-{i}.png";
                    using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    // PNG encoding targets a seekable stream before writing to ZIP.
                    using var png = new MemoryStream();
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(Opaque(item.FullImage())));
                    encoder.Save(png);
                    png.Position = 0;
                    png.CopyTo(entry);
                }
            }
            File.Move(temp, destination, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static BitmapSource Opaque(BitmapSource image) =>
        image.Format == PixelFormats.Bgr24 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);

    public static BitmapSource BuildSheet(IReadOnlyList<GalleryItem> items)
    {
        if (items.Count == 0) throw new ArgumentException("Choose at least one screenshot.");
        const int gap = 24;
        var bestScore = double.PositiveInfinity;
        var bestColumns = 1;
        var width = 0;
        var height = 0;
        var occupied = items.Sum(item => (long)item.Width * item.Height);
        for (var columns = 1; columns <= items.Count; columns++)
        {
            var rows = items.Chunk(columns).ToArray();
            var w = rows.Max(row => RowWidth(row, gap)) + gap * 2;
            var h = rows.Sum(row => row.Max(item => item.Height)) + gap * (rows.Length + 1);
            var score = Math.Abs(Math.Log((double)w / h / (4.0 / 3))) + .35 * (1 - (double)occupied / ((long)w * h));
            if (score >= bestScore) continue;
            (bestScore, bestColumns, width, height) = (score, columns, w, h);
        }

        if ((long)width * height > MaximumPixels) throw new ArgumentException("Select fewer screenshots for the sheet.");
        var stride = width * 3;
        var buffer = new byte[stride * height];
        for (var i = 0; i < buffer.Length; i += 3)
        {
            buffer[i] = 0x21;
            buffer[i + 1] = 0x1a;
            buffer[i + 2] = 0x17;
        }
        var y = gap;
        foreach (var row in items.Chunk(bestColumns))
        {
            var rowHeight = row.Max(item => item.Height);
            var x = (width - RowWidth(row, gap)) / 2.0;
            foreach (var item in row)
            {
                var image = Opaque(item.FullImage());
                var offset = (int)Math.Round(y + (rowHeight - item.Height) / 2.0) * stride + (int)Math.Round(x) * 3;
                image.CopyPixels(Int32Rect.Empty, buffer, stride, offset);
                x += item.Width + gap;
            }
            y += rowHeight + gap;
        }
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, buffer, stride);
        result.Freeze();
        return result;
    }

    private static int RowWidth(IReadOnlyList<GalleryItem> row, int gap) =>
        row.Sum(item => item.Width) + gap * (row.Count - 1);
}
