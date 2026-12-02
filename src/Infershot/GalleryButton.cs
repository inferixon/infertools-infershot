using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Infershot;

internal sealed class GalleryButton : Button
{
    private static readonly ControlTemplate Skin = ButtonSkin();
    internal static readonly DropShadowEffect Glow = CreateGlow();
    private static readonly Dictionary<string, Geometry> Glyphs = new()
    {
        ["copy"] = Geometry.Parse("M8,8 H20 V21 H8 Z M16,8 V3 H3 V16 H8"),
        ["copied"] = Geometry.Parse("M8,8 H20 V21 H8 Z M16,8 V3 H3 V16 H8 M10,14 L13,17 18,11"),
        ["archive"] = Geometry.Parse("M12,3 V15 M7,10 L12,15 17,10 M4,16 V21 H20 V16"),
        ["screenshots"] = Geometry.Parse("M3,5 H21 V19 H3 Z M4,17 L9,11 13,15 17,10 20,13"),
        ["sheets"] = Geometry.Parse("M3,5 H21 V19 H3 Z M12,5 V19 M3,12 H21"),
        ["all"] = Geometry.Parse("M4,4 H20 V20 H4 Z M7,12 L10,15 17,8"),
        ["none"] = Geometry.Parse("M4,4 H20 V20 H4 Z"),
        ["trash"] = Geometry.Parse("M4,6 H20 M9,3 H15 M6,8 L7,21 H17 L18,8 M10,10 V18 M14,10 V18"),
        ["previous"] = Geometry.Parse("M16,5 L8,12 16,19"),
        ["next"] = Geometry.Parse("M8,5 L16,12 8,19"),
        ["close"] = Geometry.Parse("M5,5 L19,19 M19,5 L5,19"),
        ["apply"] = Geometry.Parse("M5,12 L10,17 19,7"),
        ["folder"] = Geometry.Parse("M3,6 H10 L12,8 H21 V19 H3 Z"),
        ["add-color"] = Geometry.Parse("M10,3 C8,7 5,10 5,14 A5,5 0 0 0 15,14 C15,10 12,7 10,3 Z M19,7 V15 M15,11 H23"),
        ["settings"] = Geometry.Parse("M10,2 H14 L15,6 17,7 21,6 23,10 20,12 20,14 22,17 19,20 16,19 14,20 13,23 H9 L8,19 6,18 3,19 1,15 4,13 4,11 2,8 5,5 8,6 10,5 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12")
    };
    private static readonly Dictionary<string, DrawingImage> Icons = new();
    private static readonly Brush IconInk = Brush("#9cbad4");
    private readonly Image glyph;
    private DispatcherTimer? copiedTimer;
    private string? copyLabel;

    public GalleryButton(string icon, string label, Action? click = null, int size = 28, int? glyphSize = null)
    {
        Width = Height = size;
        Cursor = Cursors.Hand;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Template = Skin;
        glyph = new Image { Width = glyphSize ?? size - 6, Height = glyphSize ?? size - 6, Stretch = Stretch.Uniform };
        Content = glyph;
        SetIcon(icon, label);
        if (click is not null) Click += (_, _) => click();
        MouseEnter += (_, _) => Refresh();
        MouseLeave += (_, _) => Refresh();
        IsEnabledChanged += (_, _) => Refresh();
    }

    public void ShowCopied(string label)
    {
        if (copiedTimer is null)
        {
            copyLabel = AutomationProperties.GetName(this);
            copiedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            copiedTimer.Tick += (_, _) => ClearCopied();
            Unloaded += (_, _) => ClearCopied();
        }
        copiedTimer.Stop();
        SetIcon("copied", label);
        copiedTimer.Start();
    }

    public void ClearCopied()
    {
        if (copiedTimer?.IsEnabled != true) return;
        copiedTimer.Stop();
        SetIcon("copy", copyLabel!);
    }

    public void SetIcon(string icon, string label)
    {
        if (!Icons.TryGetValue(icon, out var image))
        {
            image = new DrawingImage(AnnotationInk.Compose(drawing =>
            {
                drawing.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 24, 24));
                drawing.DrawGeometry(null, AnnotationInk.Stroke(IconInk, 1.8), Glyphs[icon]);
            }));
            image.Freeze();
            Icons.Add(icon, image);
        }
        glyph.Source = image;
        AutomationProperties.SetName(this, label);
    }

    private void Refresh()
    {
        glyph.Opacity = IsEnabled ? 1 : .55;
        glyph.Effect = IsEnabled && IsMouseOver ? Glow : null;
    }

    internal static Brush Brush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    private static DropShadowEffect CreateGlow()
    {
        var effect = new DropShadowEffect { Color = Color.FromRgb(201, 226, 251), BlurRadius = 8, ShadowDepth = 0, Opacity = .7 };
        effect.Freeze();
        return effect;
    }

    internal static ControlTemplate ButtonSkin()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(BorderThicknessProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }
}
