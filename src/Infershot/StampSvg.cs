using System.IO;
using System.Windows.Media.Imaging;
using System.Xml;
using Svg;

namespace Infershot;

internal static class StampSvg
{
    static StampSvg()
    {
        SvgDocument.DisableDtdProcessing = true;
        SvgDocument.ResolveExternalXmlEntites = ExternalType.None;
        SvgDocument.ResolveExternalImages = ExternalType.None;
        SvgDocument.ResolveExternalElements = ExternalType.None;
    }

    public static BitmapSource Render(Stream file, int size)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        try
        {
            using (var reader = XmlReader.Create(file, settings))
                CheckDocument(reader);
            file.Position = 0;
            using var svgReader = XmlReader.Create(file, settings);
            var document = SvgDocument.Open<SvgDocument>(svgReader);
            var bounds = document.GetDimensions();
            if (!float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) ||
                bounds.Width <= 0 || bounds.Height <= 0)
                throw new FormatException("The SVG needs positive dimensions or a viewBox.");
            var scale = size / (double)Math.Max(bounds.Width, bounds.Height);
            var width = Math.Max(1, (int)Math.Round(bounds.Width * scale));
            var height = Math.Max(1, (int)Math.Round(bounds.Height * scale));
            using var image = document.Draw(width, height);
            if (image is null) throw new FormatException("Could not render the SVG.");
            using var png = new MemoryStream();
            image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            png.Position = 0;
            return StampImage.ReadPng(png, size);
        }
        catch (Exception error) when (error is XmlException or System.Runtime.InteropServices.ExternalException or
                                      InvalidOperationException or OverflowException)
        {
            throw new FormatException("Could not render this SVG as a stamp.", error);
        }
    }

    private static void CheckDocument(XmlReader reader)
    {
        const string svgNamespace = "http://www.w3.org/2000/svg";
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "svg" ||
            reader.NamespaceURI is not ("" or svgNamespace))
            throw new FormatException("Choose an SVG image.");
        var elements = 0;
        do
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (++elements > 4096 || reader.Depth > 48)
                throw new FormatException("The SVG is too complex for a stamp.");
            // Exclude embedded raster content and potentially expanding render graphs.
            if ((reader.NamespaceURI is "" or svgNamespace) &&
                reader.LocalName is ("script" or "foreignObject" or "image" or "feImage" or "use" or "filter"))
                throw new FormatException("Choose an SVG with self-contained paths or shapes, without images, filters or symbol references.");
        } while (reader.Read());
    }
}
