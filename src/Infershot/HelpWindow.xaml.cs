using System.Windows;
using System.Windows.Input;

namespace Infershot;

internal partial class HelpWindow : Window
{
    internal const string WindowTitle = "InferShot • Help";

    public HelpWindow()
    {
        InitializeComponent();
        Title = WindowTitle;
        FontFamily = UiTypography.Font;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        HeadingSlot.Child = WindowBrand.Header(Title, Foreground);
        CloseSlot.Child = WindowBrand.CreateCloseButton(this);
        Loaded += (_, _) => Guide.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
    }

    public void ShowShortcuts(CaptureSettings settings)
    {
        var markup = settings.Markup;
        var clipboard = settings.Copy ? " InferShot also copies the image to the clipboard." : "";
        CaptureKeys.Text = $"Press {settings.Capture}, then drag to select an area. Drag the handles to resize it. With no tool selected, drag inside the frame to move it. Press {settings.Save} to save.{clipboard}";
        MouseKeys.Text = $"Mouse shortcuts also work inside the frame. Line: {markup.LineStart} to start, {markup.LineFinish} to finish. Arrow: {markup.ArrowStart} to start, {markup.ArrowFinish} to finish.";
        EditKeys.Text = $"Use {markup.Undo} to undo and {markup.Redo} or {markup.AlternateRedo} to redo. Clear removes the marks in the frame. Press {settings.Cancel} to cancel an unfinished mark or close the capture.";
        ManagerKey.Text = $"Press {settings.Manager} to open the manager. Drag the title bar to move it. Use the page arrows to browse older or newer images.";
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
