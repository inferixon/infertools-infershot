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
        CaptureKeys.Text = $"Press {settings.Capture.DisplayText}, then drag to select an area. The frame and toolbar stay on the monitor where the drag starts. Drag the handles to resize it. With no tool selected, drag inside the frame to move it. Press {settings.Save.DisplayText} to save.{clipboard} Press {settings.Fullscreen.DisplayText} to capture the entire monitor under the pointer without opening the frame.";
        MouseKeys.Text = $"Mouse shortcuts also work inside the frame. Line: {markup.LineStart.DisplayText} to start, {markup.LineFinish.DisplayText} to finish. Arrow: {markup.ArrowStart.DisplayText} to start, {markup.ArrowFinish.DisplayText} to finish.";
        EditKeys.Text = $"Use {markup.Undo.DisplayText} to undo and {markup.Redo.DisplayText} to redo. Clear removes the marks in the frame. Press {settings.Cancel.DisplayText} to cancel an unfinished mark or close the capture.";
        ManagerKey.Text = $"Press {settings.Manager.DisplayText} to open the manager. Drag the title bar to move it. Use the page arrows to browse older or newer images.";
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
