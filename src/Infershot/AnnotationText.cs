using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Infershot;

internal sealed class AnnotationText
{
    private readonly List<(BitmapSource Image, Rect Bounds)> emoji = [];

    internal AnnotationText(string value, FormattedText layout, Dictionary<string, BitmapSource> artwork)
    {
        Layout = layout;
        for (var start = 0; start < value.Length;)
        {
            var length = StringInfo.GetNextTextElementLength(value.AsSpan(start));
            if (length != 1 || !char.IsAscii(value[start]))
            {
                var element = value.Substring(start, length);
                if (!artwork.TryGetValue(element, out var image) && StampImage.FromEmoji(element) is { } stamp)
                {
                    image = stamp.Bitmap;
                    artwork.Add(element, image);
                }
                if (image is not null && layout.BuildHighlightGeometry(default, start, length) is { } geometry)
                {
                    var cell = geometry.Bounds;
                    if (cell.Width > 0 && cell.Height > 0)
                    {
                        var scale = Math.Min(cell.Width / image.PixelWidth, cell.Height / image.PixelHeight);
                        var width = image.PixelWidth * scale;
                        var height = image.PixelHeight * scale;
                        emoji.Add((image, new Rect(cell.X + (cell.Width - width) / 2,
                            cell.Y + (cell.Height - height) / 2, width, height)));
                        layout.SetForegroundBrush(Brushes.Transparent, start, length);
                    }
                }
            }
            start += length;
        }
    }

    internal FormattedText Layout { get; }
    internal bool HasEmoji => emoji.Count != 0;

    internal void Draw(DrawingContext drawing, Point origin)
    {
        drawing.DrawText(Layout, origin);
        foreach (var (image, bounds) in emoji)
        {
            var destination = bounds;
            destination.Offset(origin.X, origin.Y);
            drawing.DrawImage(image, destination);
        }
    }
}
