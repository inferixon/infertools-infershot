using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Infershot;

internal static class TextNote
{
    public static Drawing Rasterize(Point origin, AnnotationText noteText, Rect desktop)
    {
        var layout = noteText.Layout;
        var padding = Math.Ceiling(layout.Baseline);
        var bounds = new Rect(origin.X - padding, origin.Y - padding,
            Math.Ceiling(layout.WidthIncludingTrailingWhitespace) + padding * 2,
            Math.Ceiling(layout.Height + Math.Abs(layout.OverhangAfter)) + padding * 2);
        bounds.Intersect(desktop);
        var visual = new DrawingVisual();
        TextOptions.SetTextRenderingMode(visual, TextRenderingMode.Grayscale);
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var drawing = visual.RenderOpen())
            noteText.Draw(drawing, new Point(origin.X - bounds.X, origin.Y - bounds.Y));

        var bitmap = new RenderTargetBitmap((int)bounds.Width, (int)bounds.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        var note = new ImageDrawing(bitmap, bounds);
        note.Freeze();
        return note;
    }
}

internal static class CaptureOutput
{
    public static BitmapSource Render(BitmapSource desktop, Int32Rect selection, DrawingGroup annotations)
    {
        var crop = new CroppedBitmap(desktop, selection);
        crop.Freeze();
        if (annotations.Children.Count == 0) return crop;

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawImage(crop, new Rect(0, 0, selection.Width, selection.Height));
            drawing.PushTransform(new TranslateTransform(-selection.X, -selection.Y));
            drawing.DrawDrawing(annotations);
            drawing.Pop();
        }
        var rendered = new RenderTargetBitmap(selection.Width, selection.Height, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        rendered.Freeze();
        return rendered;
    }

    public static string Save(BitmapSource image, CaptureSettings settings)
    {
        Directory.CreateDirectory(settings.Folder);
        var temp = Path.Combine(settings.Folder, $".infershot-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                BitmapEncoder encoder = settings.Format == "png"
                    ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = settings.Quality };
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(stream);
            }
            var extension = settings.Format == "jpg" ? "jpe?g" : "png";
            var pattern = new Regex("^" + Regex.Escape(settings.FilenameMask)
                .Replace(Regex.Escape("{nnn}"), "([0-9]+)") + "\\." + extension + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            long highest = 0;
            foreach (var file in Directory.EnumerateFiles(settings.Folder, "*." + (settings.Format == "jpg" ? "jp*g" : "png")))
            {
                var match = pattern.Match(Path.GetFileName(file));
                if (match.Success && long.TryParse(match.Groups[1].ValueSpan, out var number))
                    highest = Math.Max(highest, number);
            }
            while (true)
            {
                var number = checked(++highest).ToString("D3", CultureInfo.InvariantCulture);
                var name = settings.FilenameMask.Replace("{nnn}", number) + "." + settings.Format;
                var path = Path.Combine(settings.Folder, name);
                try { File.Move(temp, path); return path; }
                catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static async Task CopyAsync(BitmapSource image)
    {
        // Convert once before retries. OLE's bitmap formats and plain CF_DIB consumers
        // should receive opaque pixels, including when the export used Pbgra32.
        var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        for (var attempt = 0; ; attempt++)
        {
            try { Clipboard.SetImage(opaque); return; }
            catch (ExternalException) when (attempt < 9) { await Task.Delay(20); }
        }
    }

    public static async Task CopySavedAsync(BitmapSource image, string path)
    {
        try { await CopyAsync(image); }
        catch (Exception error)
        {
            throw new InvalidOperationException(
                $"Saved to {path}.{Environment.NewLine}{Environment.NewLine}Could not copy to the clipboard. {error.Message}", error);
        }
    }
}
