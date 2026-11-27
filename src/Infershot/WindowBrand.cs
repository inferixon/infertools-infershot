using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Infershot;

internal static class WindowBrand
{
    internal const int HeaderHeight = 34;
    internal const string SettingsTitle = "InferShot • Settings";
    internal const string ManagerTitle = "InferShot • Screenshot Manager";
    private const int CloseSize = 28;
    private static BitmapSource? mark;

    internal static Stream OpenIcon() =>
        typeof(WindowBrand).Assembly.GetManifestResourceStream("Infershot.AppIcon")
        ?? throw new InvalidOperationException("The InferShot icon is missing.");

    internal static FrameworkElement Header(string title, Brush ink)
    {
        var row = new DockPanel { Height = HeaderHeight, VerticalAlignment = VerticalAlignment.Center };
        var icon = new Image
        {
            Source = mark ??= LoadMark(), Width = 20, Height = 20,
            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(icon);
        var heading = new TextBlock
        {
            Text = title, Foreground = ink, FontSize = 14, FontWeight = FontWeights.SemiBold,
            FontFamily = UiTypography.Font,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAutomationId(heading, "WindowHeading");
        row.Children.Add(heading);
        return row;
    }

    internal static GalleryButton CreateCloseButton(Window window)
    {
        var button = new GalleryButton("close", "Close", window.Close, CloseSize);
        void Reveal()
        {
            var visible = window.IsMouseOver || button.IsKeyboardFocusWithin;
            button.Opacity = visible ? 1 : 0;
            button.IsHitTestVisible = visible;
        }
        window.MouseEnter += (_, _) => Reveal();
        window.MouseLeave += (_, _) => Reveal();
        button.IsKeyboardFocusWithinChanged += (_, _) => Reveal();
        Reveal();
        return button;
    }

    private static BitmapSource LoadMark()
    {
        using var stream = OpenIcon();
        var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var small = decoder.Frames.MinBy(frame => Math.Abs(frame.PixelWidth - 32))!;
        var image = new WriteableBitmap(small);
        image.Freeze();
        return image;
    }
}
