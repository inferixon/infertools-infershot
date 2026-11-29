using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Infershot;

internal sealed record GalleryFile(string Path, DateTime Modified, bool IsSheet)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

internal sealed record GalleryScan(IReadOnlyList<GalleryItem> Items);

internal sealed class GalleryItem(GalleryFile file, byte[] source, int width, int height, BitmapSource thumbnail)
{
    public GalleryFile File { get; } = file;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public BitmapSource Thumbnail { get; } = thumbnail;

    public BitmapSource FullImage() => Decode(source);
    public static BitmapSource Decode(byte[] bytes, int decodeWidth = 0, int decodeHeight = 0)
    {
        using var stream = new MemoryStream(bytes, writable: false);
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
}

internal static class GalleryStorage
{
    private const long MaximumPixels = 100_000_000;
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };

    public static string RecoveryFolder => Path.Combine(CaptureSettings.UserStateFolder, "Trash");

    private static IEnumerable<GalleryFile> Enumerate(string folder)
    {
        // Enumerate direct files only. Missing folders are normal on first run.
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) continue;
            var sheet = file.Name.StartsWith("ScreenSheet-", StringComparison.OrdinalIgnoreCase);
            if (ImageExtensions.Contains(file.Extension))
                yield return new GalleryFile(file.FullName, file.LastWriteTimeUtc, sheet);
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
        foreach (var file in files)
        {
            if ((file.IsSheet ? sheetCount : shotCount) >= limit) continue;
            try
            {
                byte[] bytes = File.ReadAllBytes(file.Path);
                using var stream = new MemoryStream(bytes, writable: false);
                var frame = BitmapDecoder.Create(stream,
                    BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.None).Frames[0];
                var (width, height) = (frame.PixelWidth, frame.PixelHeight);
                if (width <= 0 || height <= 0 || (long)width * height > MaximumPixels) continue;
                // Decode a small preview once. Full-size pixels are needed only
                // for copy, sheets or archive, and always come from this snapshot.
                var preview = width >= height
                    ? GalleryItem.Decode(bytes, Math.Min(thumbnailSize, width))
                    : GalleryItem.Decode(bytes, decodeHeight: Math.Min(thumbnailSize, height));
                items.Add(new GalleryItem(file, bytes, width, height, preview));
                if (file.IsSheet) sheetCount++;
                else shotCount++;
                if (shotCount == limit && sheetCount == limit) break;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                NotSupportedException or ArgumentException or InvalidOperationException)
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
