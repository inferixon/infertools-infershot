using System.Windows.Media;

namespace Infershot;

internal static class UiTypography
{
    internal static FontFamily Font { get; } = new(new Uri("pack://application:,,,/"),
        "/Infershot;component/Fonts/#Orbitron, Segoe UI, Segoe UI Emoji");
}
